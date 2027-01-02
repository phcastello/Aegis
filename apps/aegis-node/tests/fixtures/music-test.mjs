// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

/** A finished "Teste com música" reply as the native side sends it. Synthetic numbers, no audio. */
const call = (distance, attempt, wake, rmsDb) => ({ distance, attempt, rmsDb, peakDb: rmsDb + 6, detectorPeak: wake ? 0.91 : 0.2, verifierScore: wake ? 0.8 : null, wouldWake: wake });
const calls = wakes => [1, 1, 2, 2, 3, 3].map((distance, index) => call(distance, (index % 2) + 1, wakes[index], -22 - distance));
const still = { modeChanged: false, volumeChanged: false, routeChanged: false, playerStopped: false };

export function musicTestFixture(overrides = {}) {
  return {
    status: 'finished', reason: null, send: 'idle', sendable: true,
    result: {
      schemaVersion: 1, status: 'finished', reason: null, restoreFailed: false, reference: { consent: false, hits: 0, tries: 0, rmsDb: null },
      restored: { mode: true, volume: true, route: true, playerActive: true },
      ways: [
        { way: 'mic', order: 1, unavailable: null, musicAloneDb: -24.3, musicVsMicDb: 0, calls: calls([true, false, false, false, false, false]), changes: still, answer: 'none' },
        { way: 'voice_recognition', order: 2, unavailable: null, musicAloneDb: -30.3, musicVsMicDb: -6, calls: calls([true, true, true, false, false, false]), changes: still, answer: 'same' },
        { way: 'communication_aec', order: 3, unavailable: 'no_maker_aec', musicAloneDb: null, musicVsMicDb: null, calls: [], changes: {}, answer: 'none' },
        { way: 'communication_aec_mode', order: 4, unavailable: null, musicAloneDb: -41.2, musicVsMicDb: -16.9, calls: calls([true, true, true, true, false, false]), changes: { ...still, volumeChanged: true, routeChanged: true, modeChanged: true }, answer: 'little' }
      ],
      ...overrides
    }
  };
}
