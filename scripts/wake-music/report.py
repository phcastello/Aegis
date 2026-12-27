#!/usr/bin/env python3
# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
"""Aggregate bench results: recall with Wilson 95% intervals, false accepts per hour with Poisson intervals,
tables (markdown) and charts. Usage: report.py BENCH_DIR"""
import collections, json, sys
from pathlib import Path
import numpy as np
from scipy.stats import chi2

R = Path(sys.argv[1]) / "results"


def wilson(k, n, z=1.96):
    if n == 0:
        return (float("nan"),) * 3
    p = k / n; d = 1 + z * z / n
    c = (p + z * z / (2 * n)) / d; h = z * np.sqrt(p * (1 - p) / n + z * z / (4 * n * n)) / d
    return p, max(0, c - h), min(1, c + h)


def poisson(k, hours):
    lo = 0 if k == 0 else chi2.ppf(0.025, 2 * k) / 2
    hi = chi2.ppf(0.975, 2 * (k + 1)) / 2
    return k / hours, lo / hours, hi / hours


def load(name):
    p = R / name
    if not p.exists():
        return {}
    out = collections.defaultdict(list)
    for l in p.read_text().splitlines():
        r = json.loads(l); out[r["cell"]].append(r)
    return out


def stats(rows, field="acc"):
    k = sum(r[field] for r in rows)
    return wilson(k, len(rows)) + (k, len(rows))


def cellkey(**kw):
    base = dict(bg=None, L=None, Lw=None, mtype=None)
    base.update(kw)
    return json.dumps(base, sort_keys=True)


def fmt(s):
    p, lo, hi, k, n = s
    return f"{100*p:.0f}% [{100*lo:.0f}-{100*hi:.0f}] ({k}/{n})"


if __name__ == "__main__":
    import matplotlib; matplotlib.use("Agg"); import matplotlib.pyplot as plt
    LS = [12, 6, 0, -6, -12, -18, -24, -30]; LW = [10, 5, 0, -5, -10, -15]
    out = []
    sets = {"aud": load("base_aud.jsonl"), "ctl": load("base_ctl.jsonl"), "all": load("base_all.jsonl")}
    nr = {}
    for k_, v_ in load("noroom_ctl.jsonl").items():  # same cells, voice without room response
        c_ = json.loads(k_); c_.pop("noroom", None); nr[json.dumps(c_, sort_keys=True)] = v_
    if nr:
        nr[cellkey(bg="dry")] = sets["ctl"].get(cellkey(bg="dry"), [])
        sets["noroom_ctl"] = nr
    ideal, duck, aec = load("ideal_aud.jsonl"), load("duck_aud.jsonl"), load("aec_aud.jsonl")
    for name, data in sets.items():
        if not data:
            continue
        out.append(f"\n### Base, conjunto `{name}`: recall do produto (primário + verificador), Wilson 95%, entre colchetes\n")
        out.append("| Condição | recall produto | só primário |\n|---|---|---|")
        rows = [("sem sala, sem ruído", cellkey(bg="dry")), ("banheiro, sem ruído", cellkey(bg="clean"))]
        rows += [(f"água sozinha, voz/água {x:+d} dB", cellkey(bg="water", Lw=x)) for x in LW]
        rows += [(f"vento sozinho, voz/vento {x:+d} dB", cellkey(bg="wind", Lw=x)) for x in LW]
        for t, tn in (("instr", "instrumental"), ("sing", "com canto")):
            rows += [(f"música {tn} sozinha, voz/música {x:+d} dB", cellkey(bg="music", L=x, mtype=t)) for x in LS]
            rows += [(f"música {tn} + água (voz/água -5 dB), voz/música {x:+d} dB", cellkey(bg="music_water", L=x, Lw=-5, mtype=t)) for x in LS]
        for label, k in rows:
            if k in data:
                out.append(f"| {label} | {fmt(stats(data[k]))} | {fmt(stats(data[k], 'cand'))} |")
    def redraw(name):
        d = load(name)
        rows_ = [r for v in d.values() for r in v if json.loads(r["cell"])["bg"] == "clean"]
        return rows_
    base_re = {"aud": redraw("redraw_aud.jsonl"), "ctl": redraw("redraw_ctl.jsonl")}
    out.append("\n### Referência honesta da sala limpa (o ruído de 3 LSB do microfone sorteado de novo, 3 vezes)\n")
    out.append("O conjunto `aud` foi escolhido porque o produto acertou a sala limpa num sorteio; num sorteio novo nem todos repetem o acerto. Esta é a linha de base justa para as outras células.\n")
    for nm, rs in base_re.items():
        if rs:
            out.append(f"- `{nm}`: sala limpa, ruído sorteado de novo: produto {fmt(stats(rs))}, só primário {fmt(stats(rs, 'cand'))}")
    (R / "tables_base.md").write_text("\n".join(out))
    VL = [0, -6, -12, -18, -24, -30]
    CELLS = [("música instrumental", "music", "instr"), ("música com canto", "music", "sing"),
             ("instrumental + água", "music_water", "instr"), ("com canto + água", "music_water", "sing")]

    def mk(bg, L, t):
        return cellkey(bg=bg, L=L, mtype=t, Lw=-5 if bg == "music_water" else None)

    def var(cellspec, **kw):
        k = json.loads(cellspec); k.update(kw); return json.dumps(k, sort_keys=True)

    def variants(prefix, base, ideal, duck, aec, title):
        o = [f"\n### {title}\n", "| Cena | voz/música | base | duck -14 dB (2a chamada) | ideal -10 dB | ideal -20 dB | ideal -30 dB | AEC alinhado | AEC +20 ms | AEC +80 ms | AEC com perdas |", "|---|---|---|---|---|---|---|---|---|---|---|"]
        for label, bg, t in CELLS:
            for L in VL:
                b = mk(bg, L, t)
                if prefix:
                    b = var(b, scene="pc", det="desktop")
                cols = [base.get(b)]
                cols += [duck.get(var(b, duck=14))]
                cols += [ideal.get(var(b, cancel=x)) for x in (10, 20, 30)]
                cols += [aec.get(var(b, aec=m)) for m in ("aligned", "late20", "late80", "gaps")]
                if any(cols):
                    o.append(f"| {label} | {L:+d} | " + " | ".join(f"{100*stats(c)[0]:.0f}% ({stats(c)[3]}/{stats(c)[4]})" if c else "-" for c in cols) + " |")
        return o

    def needed(base, ideal, target, prefix="", ref=1.0):
        o = []
        target = target * ref
        for label, bg, t in CELLS:
            for L in (-12, -18, -24, -30):
                b = mk(bg, L, t)
                if prefix:
                    b = var(b, scene="pc", det="desktop")
                pts = [(0, base.get(b))] + [(x, ideal.get(var(b, cancel=x))) for x in (10, 20, 30)]
                pts = [(x, stats(c)[0]) for x, c in pts if c]
                got = ">30"
                for (x0, p0), (x1, p1) in zip(pts, pts[1:]):
                    if p0 >= target:
                        got = "0"; break
                    if p1 >= target:
                        got = f"{x0 + (target - p0) / (p1 - p0) * (x1 - x0):.0f}"; break
                else:
                    if pts and pts[0][1] >= target:
                        got = "0"
                o.append((label, L, got))
        return o

    out2 = []
    ideal_c = load("ideal_ctl.jsonl")
    for name in ("aud", "ctl"):
        base = sets[name]
        if base and ideal and name == "aud":
            out2 += variants("", base, ideal, duck, aec, f"Variantes, conjunto `{name}` (celular, produto: primário + verificador)")
        if base and ideal_c and name == "ctl":
            out2 += variants("", base, ideal_c, {}, {}, f"Variantes, conjunto `{name}` (controle com vozes do treino, banheiro; só cancelador ideal)")
    for target in (0.5, 0.8):
        if ideal:
            out2.append(f"\n### Cancelamento ideal necessário (dB) para recuperar {int(target*100)}% do recall da sala limpa, conjunto `aud`, celular\n")
            out2.append("| Cena | -12 | -18 | -24 | -30 |\n|---|---|---|---|---|")
            ref = stats(base_re["aud"])[0] if base_re["aud"] else 1.0
            nd = needed(sets["aud"], ideal, target, ref=ref)
            for label, _, _ in CELLS:
                out2.append(f"| {label} | " + " | ".join(g for l, L, g in nd if l == label) + " |")
    for target in (0.5, 0.8):
        if ideal_c:
            rc = [r for v_ in load("redraw_ctl.jsonl").values() for r in v_ if json.loads(r["cell"])["bg"] == "clean"]
            out2.append(f"\n### Cancelamento ideal necessário (dB) para recuperar {int(target*100)}% do recall da sala limpa, conjunto `ctl` (vozes do treino)\n")
            out2.append("| Cena | -12 | -18 | -24 | -30 |\n|---|---|---|---|---|")
            nd = needed(sets["ctl"], ideal_c, target, ref=stats(rc)[0] if rc else 1.0)
            for label, _, _ in CELLS:
                out2.append(f"| {label} | " + " | ".join(g for l, L, g in nd if l == label) + " |")
    mwd = load("noroom_mw_ctl.jsonl")
    if mwd:
        out2.append("\n### Música + água fraca (voz 10 dB acima da água), sem sala, vozes do treino (controle): recall por cancelamento ideal\n")
        out2.append("| Música | voz/música | sem cancelar | -10 dB | -20 dB | -30 dB |\n|---|---|---|---|---|---|")
        for t, tn in (("instr", "instrumental"), ("sing", "com canto")):
            for L in VL:
                row = []
                for c in (0, 10, 20, 30):
                    k = json.loads(cellkey(bg="music_water", L=L, Lw=10, mtype=t)); k["noroom"] = True
                    if c:
                        k["cancel"] = c
                    v_ = mwd.get(json.dumps(k, sort_keys=True))
                    row.append(f"{100*stats(v_)[0]:.0f}% ({stats(v_)[3]}/{stats(v_)[4]})" if v_ else "-")
                out2.append(f"| {tn} | {L:+d} | " + " | ".join(row) + " |")
    if mwd:
        def mwp(t, L, c):
            k = json.loads(cellkey(bg="music_water", L=L, Lw=10, mtype=t)); k["noroom"] = True
            if c:
                k["cancel"] = c
            v_ = mwd.get(json.dumps(k, sort_keys=True))
            return stats(v_)[0] if v_ else None
        for target in (0.5, 0.8):
            out2.append(f"\n### Música + água fraca, sem sala (controle): cancelamento ideal (dB) para recuperar {int(target*100)}% do que se ouve quando a música some (+0 dB com 30 dB de cancelamento)\n")
            out2.append("| Música | -12 | -18 | -24 | -30 |\n|---|---|---|---|---|")
            for t, tn in (("instr", "instrumental"), ("sing", "com canto")):
                ref = mwp(t, 0, 30) * target
                cells_ = []
                for L in (-12, -18, -24, -30):
                    pts = [(c, mwp(t, L, c)) for c in (0, 10, 20, 30)]
                    got = ">30"
                    for (x0, p0), (x1, p1) in zip(pts, pts[1:]):
                        if p0 >= ref:
                            got = "0"; break
                        if p1 >= ref:
                            got = f"{x0 + (ref - p0) / (p1 - p0) * (x1 - x0):.0f}"; break
                    cells_.append(got)
                out2.append(f"| {tn} (alvo {ref*100:.0f}%) | " + " | ".join(cells_) + " |")
    pcb, pci, pca = load("pc_base_aud.jsonl"), load("pc_ideal_aud.jsonl"), load("pc_aec_aud.jsonl")
    if pcb:
        pr0 = [r for v_ in load("pc_redraw_aud.jsonl").values() for r in v_]
        if pr0:
            out2.append(f"\nPC, sala limpa, ruído sorteado de novo (referência justa): {fmt(stats(pr0))}\n")
        out2 += variants("pc", pcb, pci, {}, pca, "Computadores (Windows/Fedora): detector openWakeWord v2, sala de estar, referência = saída do sistema")
        for target in (0.5, 0.8):
            if pci:
                out2.append(f"\n### PC: cancelamento ideal necessário (dB) para recuperar {int(target*100)}% do recall da sala limpa\n")
                out2.append("| Cena | -12 | -18 | -24 | -30 |\n|---|---|---|---|---|")
                pr = [r for v_ in load("pc_redraw_aud.jsonl").values() for r in v_]
                nd = needed(pcb, pci, target, "pc", ref=stats(pr)[0] if pr else 1.0)
                for label, _, _ in CELLS:
                    out2.append(f"| {label} | " + " | ".join(g for l, L, g in nd if l == label) + " |")
    # false accepts per hour
    neg = [json.loads(l) for l in (R / "neg.jsonl").read_text().splitlines()] if (R / "neg.jsonl").exists() else []
    if neg:
        out2.append("\n### Falsos aceites por hora (fala sem a palavra, FLEURS pt-BR teste), produto: primário + verificador\n")
        out2.append("| Fundo | horas | candidatos do primário | execuções do verificador | aceites finais | aceites/h [IC 95% Poisson] | candidatos/h |\n|---|---|---|---|---|---|---|")
        groups = collections.defaultdict(list)
        for r in neg:
            groups[r["kind"]].append(r); groups["TOTAL"].append(r)
        for kname, rs in sorted(groups.items(), key=lambda kv: (kv[0] == "TOTAL", kv[0])):
            h = sum(r["seconds"] for r in rs) / 3600; c = sum(r["cand"] for r in rs); a_ = sum(r["acc"] for r in rs)
            rate = poisson(a_, h)
            out2.append(f"| {kname} | {h:.2f} | {c} | {c} | {a_} | {rate[0]:.2f} [{rate[1]:.2f}-{rate[2]:.2f}] | {c/h:.1f} |")
    (R / "tables_variants.md").write_text("\n".join(out2))
    # charts
    fig, ax = plt.subplots(1, 4, figsize=(22, 4.8), sharey=True)
    colors = {"instr": "#1f77b4", "sing": "#d62728"}
    for a_, (name, ttl) in zip(ax, (("aud", "vozes novas que o detector ouve na sala limpa"), ("ctl", "controle: vozes do treino, banheiro"), ("noroom_ctl", "controle: vozes do treino, sem sala"), ("all", "vozes novas, amostra sem filtro"))):
        d = sets[name]
        if not d:
            continue
        for t, ls in (("instr", "-"), ("sing", "--")):
            for bg, mk_, lab in (("music", "o", "música"), ("music_water", "s", "música + água")):
                pts = [(L, *stats(d[mk(bg, L, t)])[:3]) for L in LS if mk(bg, L, t) in d]
                if pts:
                    x, p, lo, hi = zip(*pts)
                    a_.errorbar(x, np.array(p) * 100, yerr=[(np.array(p) - lo) * 100, (np.array(hi) - np.array(p)) * 100], marker=mk_, ls=ls, color=colors[t], capsize=2, label=f"{lab} {'instr.' if t == 'instr' else 'canto'}")
        a_.set_title(ttl, fontsize=10); a_.set_xlabel("voz menos música no microfone (dB)"); a_.invert_xaxis(); a_.grid(alpha=.3)
    ax[0].set_ylabel("recall do produto (%)"); ax[0].legend(fontsize=8)
    fig.tight_layout(); fig.savefig(R / "fig_recall_musica.png", dpi=110)
    if aec and ideal:
        fig, ax = plt.subplots(1, 4, figsize=(18, 4.4), sharey=True)
        base = sets["aud"]
        for a_, (label, bg, t) in zip(ax, CELLS):
            def curve(get, lab, **st):
                pts = [(L, stats(get(L))[0] * 100) for L in VL if get(L)]
                if pts:
                    a_.plot(*zip(*pts), label=lab, **st)
            curve(lambda L: base.get(mk(bg, L, t)), "base", color="k", lw=2)
            curve(lambda L: duck.get(var(mk(bg, L, t), duck=14)), "duck -14 dB", color="gray", ls=":")
            for x, c in ((10, "#9ecae1"), (20, "#4292c6"), (30, "#08519c")):
                curve(lambda L, x=x: ideal.get(var(mk(bg, L, t), cancel=x)), f"ideal -{x} dB", color=c, ls="--")
            for m, c in (("aligned", "#31a354"), ("late20", "#fd8d3c"), ("late80", "#e6550d"), ("gaps", "#756bb1")):
                curve(lambda L, m=m: aec.get(var(mk(bg, L, t), aec=m)), f"AEC {m}", color=c, marker=".")
            a_.set_title(label); a_.set_xlabel("voz menos música (dB)"); a_.invert_xaxis(); a_.grid(alpha=.3)
        ax[0].set_ylabel("recall do produto (%)"); ax[0].legend(fontsize=7)
        fig.tight_layout(); fig.savefig(R / "fig_variantes.png", dpi=110)
    if mwd:
        fig, ax = plt.subplots(1, 2, figsize=(11, 4.2), sharey=True)
        for a_, (t, tn) in zip(ax, (("instr", "instrumental"), ("sing", "com canto"))):
            for c, col in ((0, "k"), (10, "#9ecae1"), (20, "#4292c6"), (30, "#08519c")):
                pts = [(L, 100 * mwp(t, L, c)) for L in VL if mwp(t, L, c) is not None]
                a_.plot(*zip(*pts), color=col, marker="o", label="sem cancelar" if c == 0 else f"cancelamento ideal -{c} dB")
            a_.set_title(f"música {tn} + água fraca (voz 10 dB acima), sem sala, vozes do treino", fontsize=9)
            a_.set_xlabel("voz menos música (dB)"); a_.invert_xaxis(); a_.grid(alpha=.3)
        ax[0].set_ylabel("recall do produto (%)"); ax[0].legend(fontsize=8)
        fig.tight_layout(); fig.savefig(R / "fig_musica_agua_fraca.png", dpi=110)
    fig, ax = plt.subplots(figsize=(6.5, 4.2))
    for name, ls in (("aud", "-"), ("ctl", "--")):
        d = sets[name]
        for bg, c in (("water", "#2ca02c"), ("wind", "#9467bd")):
            pts = [(x, *stats(d[cellkey(bg=bg, Lw=x)])[:3]) for x in LW if cellkey(bg=bg, Lw=x) in d]
            if pts:
                x, p, lo, hi = zip(*pts); ax.errorbar(x, np.array(p) * 100, yerr=[(np.array(p) - lo) * 100, (np.array(hi) - np.array(p)) * 100], ls=ls, color=c, marker="o", capsize=2, label=f"{'água' if bg == 'water' else 'vento'} ({'vozes novas' if name == 'aud' else 'controle'})")
    ax.invert_xaxis(); ax.set_xlabel("voz menos ruído (dB)"); ax.set_ylabel("recall do produto (%)"); ax.legend(fontsize=8); ax.grid(alpha=.3)
    fig.tight_layout(); fig.savefig(R / "fig_agua_vento.png", dpi=110)
    print("ok")
