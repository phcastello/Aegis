// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

//! Stream Open v2 with single-threaded ONNX Runtime CPU sessions.
use gtk::prelude::*;
use ort::{session::Session, value::TensorRef};
use sha2::{Digest, Sha256};
use std::{
    fs::{self, File},
    io::{Cursor, Read, Write},
    os::unix::fs::DirBuilderExt,
    path::{Path, PathBuf},
    sync::mpsc,
};
use tauri::Manager;

const MODEL_FILE: &str = "aegis-open-v2.zip";
pub(crate) const BUNDLE_DIGEST: &str = "3502c2bf98200daaec17b772f273942064ba3fd7431d62b21fdd77fb9f33c719";
const ARCHIVE_LIMIT: u64 = 4 * 1024 * 1024;
const BLOCK: usize = 1280;
const OVERLAP: usize = 480;

fn verify(bytes: &[u8]) -> Result<(), &'static str> {
    if bytes.len() as u64 > ARCHIVE_LIMIT || format!("{:x}", Sha256::digest(bytes)) != BUNDLE_DIGEST {
        return Err("model_invalid");
    }
    Ok(())
}

fn read_bundle(path: &Path) -> Result<Vec<u8>, &'static str> {
    let mut bytes = Vec::new();
    File::open(path)
        .map_err(|_| "model_missing")?
        .take(ARCHIVE_LIMIT + 1)
        .read_to_end(&mut bytes)
        .map_err(|_| "model_read_failed")?;
    verify(&bytes)?;
    Ok(bytes)
}

pub fn installed(dir: &Path) -> bool {
    dir.join(MODEL_FILE).is_file()
}

fn pick_bundle(app: &tauri::AppHandle) -> Result<Option<PathBuf>, &'static str> {
    let app_handle = app.clone();
    let (send, receive) = mpsc::channel();
    app.run_on_main_thread(move || {
        let parent = app_handle
            .get_webview_window("main")
            .and_then(|window| window.gtk_window().ok());
        let dialog = gtk::FileChooserNative::new(
            Some("Importar modelo privado da Aegis"),
            parent.as_ref(),
            gtk::FileChooserAction::Open,
            Some("Importar"),
            Some("Cancelar"),
        );
        let filter = gtk::FileFilter::new();
        filter.set_name(Some("Modelo da Aegis (*.zip)"));
        filter.add_pattern("*.zip");
        dialog.add_filter(filter);
        dialog.set_modal(true);
        let result = match dialog.run() {
            gtk::ResponseType::Accept => dialog.filename().map(Some).ok_or("model_read_failed"),
            _ => Ok(None),
        };
        dialog.destroy();
        let _ = send.send(result);
    })
    .map_err(|_| "picker_failed")?;
    receive.recv().map_err(|_| "picker_failed")?
}

pub fn import(app: &tauri::AppHandle, dir: &Path) -> Result<(), &'static str> {
    let Some(path) = pick_bundle(app)? else {
        return Ok(());
    };
    install(dir, &read_bundle(&path)?)
}

/// Verifies the pinned digest, loads the bundle and replaces the installed one atomically; any failure leaves it untouched.
pub fn install(dir: &Path, bytes: &[u8]) -> Result<(), &'static str> {
    verify(bytes)?;
    let mut candidate = Detector::from_bundle(bytes)?;
    // Both the startup and steady-state mel graph shapes must be usable.
    for _ in 0..2 {
        candidate.accept(&[0; BLOCK])?;
    }
    fs::DirBuilder::new()
        .recursive(true)
        .mode(0o700)
        .create(dir)
        .map_err(|_| "model_save_failed")?;
    let mut staged = tempfile::NamedTempFile::new_in(dir).map_err(|_| "model_save_failed")?;
    staged
        .write_all(bytes)
        .and_then(|_| staged.as_file().sync_all())
        .map_err(|_| "model_save_failed")?;
    staged
        .persist(dir.join(MODEL_FILE))
        .map_err(|_| "model_save_failed")?;
    Ok(())
}

fn load_graph(bytes: &[u8]) -> Result<Session, &'static str> {
    let load = || -> ort::Result<Session> {
        Session::builder()?
            .with_intra_threads(1)?
            .with_inter_threads(1)?
            .with_intra_op_spinning(false)?
            .with_inter_op_spinning(false)?
            .commit_from_memory(bytes)
    };
    let session = load().map_err(|_| "model_runtime_unavailable")?;
    if session.inputs().len() != 1 || session.outputs().len() != 1 {
        return Err("model_invalid");
    }
    Ok(session)
}

fn infer(
    graph: &mut Session,
    shape: &[usize],
    data: &[f32],
    output_limit: usize,
) -> Result<Vec<f32>, &'static str> {
    let input = TensorRef::from_array_view((shape, data)).map_err(|_| "model_inference_failed")?;
    let output = graph
        .run(ort::inputs![input])
        .map_err(|_| "model_inference_failed")?;
    let value = output.values().next().ok_or("model_invalid_output")?;
    let (_, values) = value
        .try_extract_tensor::<f32>()
        .map_err(|_| "model_invalid_output")?;
    if values.is_empty() || values.len() > output_limit || values.iter().any(|x| !x.is_finite()) {
        return Err("model_invalid_output");
    }
    Ok(values.to_vec())
}

pub struct Detector {
    mel: Session,
    embedding: Session,
    keyword: Session,
    mel_history: Vec<f32>,
    features: Vec<f32>,
    pending: Vec<i16>,
    overlap: Vec<i16>,
    blocks: u64,
    last_hit: Option<u64>,
    below: u8,
    armed: bool,
}

impl Detector {
    pub fn open(dir: &Path) -> Result<Self, &'static str> {
        Self::from_bundle(&read_bundle(&dir.join(MODEL_FILE))?)
    }

    fn from_bundle(bytes: &[u8]) -> Result<Self, &'static str> {
        let mut archive = zip::ZipArchive::new(Cursor::new(bytes)).map_err(|_| "model_invalid")?;
        let mut entry = |name| {
            let mut bytes = Vec::new();
            archive
                .by_name(name)
                .map_err(|_| "model_invalid")?
                .take(ARCHIVE_LIMIT + 1)
                .read_to_end(&mut bytes)
                .map_err(|_| "model_invalid")?;
            if bytes.is_empty() || bytes.len() as u64 > ARCHIVE_LIMIT {
                return Err("model_invalid");
            }
            Ok(bytes)
        };
        let seed = entry("initial_features.f32le")?;
        if seed.len() != 16 * 96 * size_of::<f32>() {
            return Err("model_invalid");
        }
        let features: Vec<f32> = seed
            .chunks_exact(4)
            .map(|chunk| f32::from_le_bytes(chunk.try_into().unwrap()))
            .collect();
        if features.iter().any(|x| !x.is_finite()) {
            return Err("model_invalid");
        }
        let _ = ort::init().with_telemetry(false).commit();
        Ok(Self {
            mel: load_graph(&entry("melspectrogram.onnx")?)?,
            embedding: load_graph(&entry("embedding_model.onnx")?)?,
            keyword: load_graph(&entry("aegis.onnx")?)?,
            mel_history: vec![1.0; 76 * 32],
            features,
            pending: Vec::with_capacity(BLOCK),
            overlap: Vec::with_capacity(OVERLAP),
            blocks: 0,
            last_hit: None,
            below: 0,
            armed: true,
        })
    }

    pub fn accept(&mut self, mut pcm: &[i16]) -> Result<Option<f32>, &'static str> {
        let mut hit = None;
        while !pcm.is_empty() {
            let count = (BLOCK - self.pending.len()).min(pcm.len());
            self.pending.extend_from_slice(&pcm[..count]);
            pcm = &pcm[count..];
            if self.pending.len() < BLOCK {
                break;
            }
            if let Some(score) = self.accept_block()? {
                hit = Some(score);
            }
        }
        Ok(hit)
    }

    fn accept_block(&mut self) -> Result<Option<f32>, &'static str> {
        let mut samples = [0.0; BLOCK + OVERLAP];
        let length = self.overlap.len() + BLOCK;
        for (out, &input) in samples
            .iter_mut()
            .zip(self.overlap.iter().chain(&self.pending))
        {
            *out = f32::from(input);
        }
        self.overlap.clear();
        self.overlap
            .extend_from_slice(&self.pending[BLOCK - OVERLAP..]);
        self.pending.clear();
        let mut frames = infer(&mut self.mel, &[1, length], &samples[..length], 8 * 32)?;
        if frames.len() % 32 != 0 {
            return Err("model_invalid_output");
        }
        for frame in &mut frames {
            *frame = *frame / 10.0 + 2.0;
        }
        append(&mut self.mel_history, &frames);
        let embedding = infer(&mut self.embedding, &[1, 76, 32, 1], &self.mel_history, 96)?;
        if embedding.len() != 96 {
            return Err("model_invalid_output");
        }
        append(&mut self.features, &embedding);
        let score = infer(&mut self.keyword, &[1, 16, 96], &self.features, 1)?[0];
        if !(0.0..=1.0).contains(&score) {
            return Err("model_invalid_output");
        }

        // Keep the same warm-up, threshold, rearm and refractory policy as Windows.
        self.blocks += 1;
        if self.blocks <= 5 {
            return Ok(None);
        }
        self.below = if score < 0.30 {
            self.below.saturating_add(1)
        } else {
            0
        };
        if self.below >= 2 {
            self.armed = true;
        }
        if self.armed && score >= 0.60 && self.last_hit.is_none_or(|last| self.blocks - last >= 13)
        {
            self.armed = false;
            self.last_hit = Some(self.blocks);
            return Ok(Some(score));
        }
        Ok(None)
    }
}

fn append(history: &mut [f32], values: &[f32]) {
    let start = history.len() - values.len();
    history.copy_within(values.len().., 0);
    history[start..].copy_from_slice(values);
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn reject_an_unpinned_bundle() {
        let dir = tempfile::tempdir().unwrap();
        assert!(matches!(Detector::open(dir.path()), Err("model_missing")));
        fs::write(dir.path().join(MODEL_FILE), b"invalid").unwrap();
        assert!(matches!(Detector::open(dir.path()), Err("model_invalid")));
    }

    #[test]
    #[ignore = "requires the private model and synthetic raw 16 kHz mono PCM fixtures"]
    fn detects_the_synthetic_phrase_and_rejects_non_wake_speech() {
        let bundle =
            std::env::var_os("AEGIS_LINUX_WAKE_BUNDLE").expect("set AEGIS_LINUX_WAKE_BUNDLE");
        let bytes = read_bundle(Path::new(&bundle)).unwrap();
        let replay = |name| {
            let path = std::env::var_os(name).expect(name);
            let pcm = fs::read(path).unwrap();
            assert!(!pcm.is_empty() && pcm.len() % 2 == 0);
            let samples: Vec<_> = pcm
                .chunks_exact(2)
                .map(|chunk| i16::from_le_bytes(chunk.try_into().unwrap()))
                .collect();
            let mut detector = Detector::from_bundle(&bytes).unwrap();
            samples
                .chunks(320)
                .filter_map(|block| detector.accept(block).unwrap())
                .count()
        };
        assert_eq!(replay("AEGIS_LINUX_WAKE_NEGATIVE_PCM"), 0);
        assert_eq!(replay("AEGIS_LINUX_WAKE_POSITIVE_PCM"), 1);
    }
}
