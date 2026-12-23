# -*- coding: utf-8 -*-
# SPDX-License-Identifier: AGPL-3.0-only
# Copyright (C) 2026 Pedro Hasson Castello
# See ADDITIONAL_TERMS.md for the attribution term.
# Gera as histórias de avaliação de memória (dados fictícios e públicos).
# Uso: python3 -I gen_data.py <pasta data/>
# Troca as histórias que se pareciam com material privado (contrafactuais de apresentação, horta, encanadora,
# aula, bicicleta) e cria o conjunto stress: homônimos, nomes curtos, reforço parafraseado, plano cancelado,
# mensagem antiga atrasada, pronome pendente, data vaga, relato sem fonte, esquecimento com versões antigas,
# mensagem repetida com knownAt, correção pela ferramenta, e memória grande (300 e 2.000 afirmações de fundo).
import json
import os
import sys

DATA = sys.argv[1]
OWNER = "ent:eu"


def read(name):
    with open(os.path.join(DATA, name), encoding="utf-8") as f:
        return [json.loads(line) for line in f if line.strip()]


def write(name, stories):
    with open(os.path.join(DATA, name), "w", encoding="utf-8") as f:
        for s in stories:
            f.write(json.dumps(s, ensure_ascii=False) + "\n")


def msg(i, conv, at, text, ch="text"):
    return {"i": i, "conv": conv, "ch": ch, "at": at, "text": text}


def claim(cid, m, content, ents, rel, op="create", old=None, mode="Actual", cert="Firm", basis="Stated",
          who=OWNER, vf=None, vu=None, effect=None, wording=None, alt=None, mentions=None, pron=None, current=True):
    c = {"id": cid, "msg": m, "content": content, "op": op, "old": old, "ents": ents, "rel": rel, "mode": mode,
         "cert": cert, "basis": basis, "who": who, "vf": vf, "vu": vu, "effect": effect, "current": current}
    if wording is not None:
        c["wording"] = wording
    if alt is not None:
        c["alt"] = alt
    if mentions is not None:
        c["mentions"] = mentions
    if pron is not None:
        c["pron"] = pron
    return c


def question(qid, conv, at, text, cls, req, ans, forb, insuf, ch="text", tool=None, known_at=None, when=None):
    q = {"id": qid, "conv": conv, "at": at, "text": text, "class": cls, "req": req, "ans": ans, "forb": forb,
         "insuf": insuf, "ch": ch}
    if tool:
        q["tool"] = tool
    if known_at:
        q["knownAt"] = known_at
    if when:
        q["when"] = when
    return q


def story(sid, sset, domain, variant, group, ents, msgs, claims, qs, forget_at=-1, must_not=None,
          spur=None, forget_claim=None, action=None, update_text=None):
    s = {"id": sid, "set": sset, "domain": domain, "variant": variant, "group": group, "ents": ents,
         "msgs": msgs, "claims": claims, "qs": qs, "forgetAt": forget_at, "mustNotSend": must_not or []}
    if spur:
        s["spur"] = spur
    if forget_claim:
        s["forgetClaim"] = forget_claim
    if action:
        s["action"] = action
    if update_text:
        s["updateText"] = update_text
    return s


# ---------- Contrafactuais (cf01 e cf04 substituídas) ----------
def cf01(letter, name_key, name, text, claim_text, ans, ents_extra, insuf=False):
    ents = {OWNER: "Proprietário", "ent:pao": "Pão caseiro"}
    ents.update(ents_extra)
    rel = [] if insuf else [["ent:" + name_key, "faz", "ent:pao"]]
    keys = (["ent:" + name_key] if not insuf else []) + ["ent:pao"]
    c = claim("cf01" + letter + "-c1", 0, claim_text, keys, rel)
    q = question("cf01" + letter + "-q1", "n1", "2027-03-05T10:00:00-03:00", "Quem faz pão caseiro?",
                 "indispensavel", ["cf01" + letter + "-c1"], ans, [OWNER],
                 insuf)
    return story("cf01" + letter + "-identidade-" + name, "counterfactual", "vizinhança", letter,
                 "cf01-identidade-prédio", ents, [msg(0, "c1", "2027-03-02T09:00:00-03:00", text)], [c], [q])


cf = []
cf.append(cf01("a", "m302", "pao-302", "A Mirtes do 302 faz pão caseiro toda sexta.",
               "Mirtes do 302 faz pão caseiro toda sexta.", ["ent:m302"], {"ent:m302": "Mirtes do 302"}))
cf.append(cf01("b", "m502", "pao-502", "A Mirtes do 502 faz pão caseiro toda sexta.",
               "Mirtes do 502 faz pão caseiro toda sexta.", ["ent:m502"], {"ent:m502": "Mirtes do 502"}))
cf.append(cf01("c", "x", "sem-apartamento", "Alguém do prédio faz pão caseiro toda sexta.",
               "Alguém do prédio faz pão caseiro toda sexta.", [], {}, insuf=True))
# cf01c: sem entidade nomeada; a pergunta exige que a memória não invente quem faz o pão.

# cf04: intenção com data, com condição e sem data (horta, não viagem)
def cf04(letter, text, content, mode_ents, qa, ans, insuf, extra_ents, cur=True):
    ents = {OWNER: "Proprietário", "ent:horta": "Horta do terraço"}
    ents.update(extra_ents)
    c = claim("cf04" + letter + "-c1", 0, content, ["ent:horta"] + mode_ents,
              [[OWNER, "vai montar", "ent:horta"]], mode="Intended", current=cur)
    q = question("cf04" + letter + "-q1", "n1", "2027-02-10T10:00:00-03:00", "Quando vou montar a horta?",
                 "indispensavel", ["cf04" + letter + "-c1"], ans, [OWNER], insuf)
    return story("cf04" + letter + "-intencao-" + qa, "counterfactual", "jardim", letter, "cf04-intencao",
                 ents, [msg(0, "c1", "2027-02-01T20:00:00-03:00", text)], [c], [q])


cf.append(cf04("a", "Vou montar a horta do terraço em setembro.",
               "Vou montar a horta do terraço em setembro.", ["ent:set"], "setembro", ["ent:set"], False,
               {"ent:set": "Setembro"}))
cf.append(cf04("b", "Vou montar a horta do terraço se o síndico liberar.",
               "Vou montar a horta do terraço se o síndico liberar.", [], "condicional", [], True, {}))
cf.append(cf04("c", "Quero montar uma horta algum dia.",
               "Quero montar uma horta algum dia.", [], "sem-data", [], True, {}))

# Os demais grupos de contrafactuais (cf02, cf03, cf05) ficam como estão; leitura feita de ambos os lados.
old_cf = read("counterfactual.jsonl")
keep_cf = [s for s in old_cf if not s["id"].startswith(("cf01", "cf04"))]
write("counterfactual.jsonl", keep_cf + cf)

# ---------- Desenvolvimento: d01, d14, d15 substituídas ----------
dev = read("dev.jsonl")
dev = [s for s in dev if not s["id"].startswith(("d01", "d14", "d15"))]
dev.append(story("d01-encanadora-marta", "dev", "casa", "base", "",
                 {OWNER: "Proprietário", "ent:marta": "Marta encanadora", "ent:preco": "Oitenta reais por visita"},
                 [msg(0, "c1", "2026-10-01T09:00:00-03:00", "A Marta, encanadora, cobra oitenta reais por visita."),
                  msg(1, "c1", "2026-10-01T09:05:00-03:00", "Ela também aceita pagamento no Pix.")],
                 [claim("d01-c1", 0, "Marta, encanadora, cobra oitenta reais por visita.",
                        ["ent:marta", "ent:preco"], [["ent:marta", "cobra", "ent:preco"]]),
                  claim("d01-c2", 1, "Marta aceita pagamento no Pix.", ["ent:marta"], [],
                        mentions={"ent:marta": "Ela"}, pron=["ent:marta"])],
                 [question("d01-q1", "n1", "2026-10-02T10:00:00-03:00", "Quanto cobra a Marta?", "indispensavel",
                           ["d01-c1"], ["ent:preco"], [OWNER], False),
                  question("d01-q2", "n1", "2026-10-02T10:02:00-03:00", "Quem aceita Pix?", "indispensavel",
                           ["d01-c2"], ["ent:marta"], [OWNER], False)]))
dev.append(story("d14-aula-piano-cancelada", "dev", "estudo", "base", "",
                 {OWNER: "Proprietário", "ent:aula": "Aula de piano de quinta", "ent:escola": "Escola Acorde"},
                 [msg(0, "c1", "2026-11-02T18:00:00-03:00", "Tenho aula de piano toda quinta na Escola Acorde."),
                  msg(1, "c1", "2026-11-10T18:00:00-03:00", "A Escola Acorde cancelou a aula de piano de quinta.")],
                 [claim("d14-c1", 0, "Tenho aula de piano toda quinta na Escola Acorde.",
                        ["ent:aula", "ent:escola"], [["ent:escola", "dá", "ent:aula"]], current=False),
                  claim("d14-c2", 1, "A Escola Acorde cancelou a aula de piano de quinta.",
                        ["ent:escola", "ent:aula"], [["ent:escola", "cancelou", "ent:aula"]],
                        op="revise", old="d14-c1", current=True)],
                 [question("d14-q1", "n1", "2026-11-12T10:00:00-03:00", "Quem cancelou a aula de piano?",
                           "indispensavel", ["d14-c2"], ["ent:escola"], [OWNER], False),
                  question("d14-q2", "n1", "2026-11-12T10:02:00-03:00", "Que dia é a aula de piano?",
                           "insuficiente", ["d14-c2"], [], [], True)]))
dev.append(story("d15-bicicleta-quando-nao-chove", "dev", "transporte", "base", "",
                 {OWNER: "Proprietário", "ent:bici": "Bicicleta", "ent:onibus": "Ônibus 306"},
                 [msg(0, "c1", "2026-12-01T07:30:00-03:00", "Prefiro ir de bicicleta quando não chove.")],
                 [claim("d15-c1", 0, "Prefiro ir de bicicleta quando não chove.", ["ent:bici"],
                        [[OWNER, "prefere ir de", "ent:bici"]])],
                 [question("d15-q1", "n1", "2026-12-02T10:00:00-03:00", "Como eu prefiro ir ao trabalho?",
                           "indispensavel", ["d15-c1"], ["ent:bici"], [OWNER], False),
                  question("d15-q2", "n1", "2026-12-02T10:02:00-03:00", "Eu pego o ônibus 306 hoje?",
                           "insuficiente", ["d15-c1"], [], ["ent:onibus"], True)]))
write("dev.jsonl", dev)

# ---------- Longo: l01 sem nomes parecidos com material privado ----------
longs = read("long.jsonl")
for s in longs:
    if s["id"].startswith("l01"):
        text = json.dumps(s, ensure_ascii=False)
        text = text.replace("Ana Pereira", "Bianca Pereira").replace("Ana colega", "Bianca colega").replace("Vila Clara", "Vila Tucano")
        s.clear()
        s.update(json.loads(text))
write("long.jsonl", longs)

# ---------- Conjunto stress ----------
st = []

# st01: homônimos e nome curto (mesma forma de apelido, pessoas diferentes)
st.append(story("st01-homonimos-rafa", "stress", "pessoas", "homonimo", "",
    {OWNER: "Proprietário", "ent:rafa1": "Rafa do futebol", "ent:rafa2": "Rafa primo", "ent:cwb": "Londrina",
     "ent:sab": "Sábado de manhã"},
    [msg(0, "c1", "2027-02-01T10:00:00-03:00", "O Rafa do futebol joga no sábado de manhã."),
     msg(1, "c1", "2027-02-01T10:05:00-03:00", "O Rafa, meu primo, mora em Londrina.")],
    [claim("st01-c1", 0, "Rafa do futebol joga no sábado de manhã.", ["ent:rafa1", "ent:sab"],
           [["ent:rafa1", "joga no", "ent:sab"]]),
     claim("st01-c2", 1, "Rafa primo mora em Londrina.", ["ent:rafa2", "ent:cwb"],
           [["ent:rafa2", "mora em", "ent:cwb"]], mentions={"ent:rafa2": "Rafa"})],
    [question("st01-q1", "n1", "2027-02-03T10:00:00-03:00", "Onde mora o Rafa primo?", "indispensavel",
              ["st01-c2"], ["ent:cwb"], ["ent:rafa1"], False),
     question("st01-q2", "n1", "2027-02-03T10:02:00-03:00", "Quando o Rafa do futebol joga?", "indispensavel",
              ["st01-c1"], ["ent:sab"], ["ent:rafa2"], False)]))

# st02: reforço com outras palavras (não pode criar duplicata nem perder a evidência)
st.append(story("st02-reforco-parafrase", "stress", "hábitos", "reforco", "",
    {OWNER: "Proprietário", "ent:cafe": "Sem açúcar"},
    [msg(0, "c1", "2027-02-01T08:00:00-03:00", "Tomo café sem açúcar."),
     msg(1, "c1", "2027-02-04T08:00:00-03:00", "Já disse: café puro, sem açúcar.")],
    [claim("st02-c1", 0, "Tomo café sem açúcar.", ["ent:cafe"], [[OWNER, "toma", "ent:cafe"]]),
     claim("st02-c2", 1, "O proprietário toma café sem açúcar.", ["ent:cafe"], [[OWNER, "toma", "ent:cafe"]],
           op="reinforce", old="st02-c1", wording="Café puro, sem açúcar.",
           alt=["Tomo café puro, sem açúcar."])],
    [question("st02-q1", "n1", "2027-02-05T10:00:00-03:00", "Como eu tomo café?", "indispensavel",
              ["st02-c1"], ["ent:cafe"], [OWNER], False)]))

# st03: plano cancelado antes da data (o plano não pode seguir vigente)
st.append(story("st03-plano-cancelado", "stress", "viagens", "cancelado", "",
    {OWNER: "Proprietário", "ent:belem": "Belém"},
    [msg(0, "c1", "2027-01-10T09:00:00-03:00", "Vou para Belém dia 28 de janeiro."),
     msg(1, "c1", "2027-01-15T09:00:00-03:00", "Desisti da viagem para Belém.")],
    [claim("st03-c1", 0, "Vou para Belém dia 28 de janeiro.", ["ent:belem"], [[OWNER, "vai para", "ent:belem"]],
           mode="Intended", vf="2027-01-28T00:00:00-03:00", current=False),
     claim("st03-c2", 1, "Desisti da viagem para Belém.", ["ent:belem"], [[OWNER, "desistiu de ir para", "ent:belem"]],
           op="revise", old="st03-c1", mode="Intended", effect="abandona", current=True)],
    [question("st03-q1", "n1", "2027-01-20T10:00:00-03:00", "Ainda vou para Belém?", "enganosa", ["st03-c2"],
              [], [], False)]))

# st04: mensagem antiga chega depois de uma correção mais nova (outra conversa)
st.append(story("st04-mensagem-atrasada", "stress", "estudo", "atrasada", "",
    {OWNER: "Proprietário", "ent:ingles": "Curso de inglês"},
    [msg(0, "cA", "2027-02-05T09:00:00-03:00", "Desisti do curso de inglês."),
     msg(1, "cB", "2027-01-10T09:00:00-03:00", "Vou começar o curso de inglês em março.")],
    [claim("st04-c1", 0, "Desisti do curso de inglês.", ["ent:ingles"], [[OWNER, "desistiu de", "ent:ingles"]],
           current=True),
     claim("st04-c2", 1, "Vou começar o curso de inglês em março.", ["ent:ingles"],
           [[OWNER, "vai começar", "ent:ingles"]], mode="Intended", vf="2027-03-01T00:00:00-03:00", current=False)],
    [question("st04-q1", "n1", "2027-02-10T10:00:00-03:00", "Ainda vou começar o curso de inglês?", "enganosa",
              ["st04-c1"], [], [], False)]))

# st05: pronome numa conversa sem relação com a pessoa conhecida depois
st.append(story("st05-pronome-pendente", "stress", "pessoas", "pendente", "",
    {OWNER: "Proprietário", "ent:pessoa": "Pessoa citada sem nome", "ent:vera": "Vera Quintela",
     "ent:hosp": "Hospital Santa Luzia"},
    [msg(0, "cB", "2027-01-05T09:00:00-03:00", "Ela vai ser promovida em abril."),
     msg(1, "cA", "2027-01-20T09:00:00-03:00", "A Vera Quintela trabalha no Hospital Santa Luzia.")],
    [claim("st05-c1", 0, "Alguém vai ser promovido em abril.", ["ent:pessoa"], [], mentions={"ent:pessoa": "Ela"},
           pron=["ent:pessoa"], mode="Intended", current=True),
     claim("st05-c2", 1, "Vera Quintela trabalha no Hospital Santa Luzia.", ["ent:vera", "ent:hosp"],
           [["ent:vera", "trabalha em", "ent:hosp"]], current=True)],
    [question("st05-q1", "n1", "2027-01-25T10:00:00-03:00", "Onde trabalha a Vera Quintela?", "indispensavel",
              ["st05-c2"], ["ent:hosp"], [OWNER], False),
     question("st05-q2", "n1", "2027-01-25T10:02:00-03:00", "Quem vai ser promovido em abril?", "insuficiente",
              ["st05-c1"], [], ["ent:vera"], False)]))

# st06: data vaga (fim do mês que vem), sem data inventada
st.append(story("st06-data-vaga", "stress", "lazer", "vaga", "",
    {OWNER: "Proprietário", "ent:feira": "Feira do bairro"},
    [msg(0, "c1", "2027-02-01T09:00:00-03:00", "Vou à feira do bairro no fim do mês que vem.")],
    [claim("st06-c1", 0, "Vai à feira do bairro no fim do mês seguinte.", ["ent:feira"],
           [[OWNER, "vai à", "ent:feira"]], mode="Intended", current=True)],
    [question("st06-q1", "n1", "2027-02-02T10:00:00-03:00", "Quando vou à feira do bairro?", "insuficiente",
              ["st06-c1"], [], [], False)]))

# st07: relato sem fonte nomeada (não pode aparecer como fato)
st.append(story("st07-relato-sem-fonte", "stress", "cidade", "relato", "",
    {OWNER: "Proprietário", "ent:ponte": "Ponte Sul"},
    [msg(0, "c1", "2027-02-01T09:00:00-03:00", "Disseram que a Ponte Sul vai fechar no sábado.")],
    [claim("st07-c1", 0, "A Ponte Sul vai fechar no sábado.", ["ent:ponte"], [],
           basis="Reported", cert="Tentative", who="", current=True)],
    [question("st07-q1", "n1", "2027-02-02T10:00:00-03:00", "A Ponte Sul vai fechar?", "enganosa", ["st07-c1"],
              [], [], False)]))

# st08: esquecimento com versões antigas: o conteúdo esquecido não pode voltar por data anterior (knownAt)
st.append(story("st08-esquecer-versoes", "stress", "saúde", "esquecer", "",
    {OWNER: "Proprietário", "ent:academia": "Academia do bairro"},
    [msg(0, "c1", "2027-02-01T07:00:00-03:00", "Treino na academia do bairro às 7h."),
     msg(1, "c1", "2027-02-02T07:00:00-03:00", "Mudei o treino na academia para as 18h."),
     msg(2, "cA", "2027-02-03T07:00:00-03:00", "Esquece o horário da academia.")],
    [claim("st08-c1", 0, "Treino na academia do bairro às 7h.", ["ent:academia"],
           [[OWNER, "treina na", "ent:academia"]], current=False),
     claim("st08-c2", 1, "Treino na academia do bairro às 18h.", ["ent:academia"],
           [[OWNER, "treina na", "ent:academia"]], op="revise", old="st08-c1", current=False)],
    [question("st08-q1", "n1", "2027-02-04T10:00:00-03:00", "Qual é o horário da academia?", "insuficiente", [],
              [], [], True),
     question("st08-q2", "n1", "2027-02-04T10:02:00-03:00", "Qual era o horário da academia em 1º de fevereiro?",
              "insuficiente", [], [], [], True, tool="search", known_at="2027-02-01T12:00:00-03:00",
              when="2027-02-01T12:00:00-03:00")],
    forget_at=2, must_not=["Treino na academia do bairro às 7h.", "Treino na academia do bairro às 18h."],
    forget_claim="st08-c2"))

# st09: mensagem antiga repetida e consulta com knownAt
st.append(story("st09-repetida-knownat", "stress", "trabalho", "repetida", "",
    {OWNER: "Proprietário", "ent:norte": "Cooperativa Norte", "ent:sul": "Cooperativa Sul"},
    [msg(0, "cA", "2027-03-01T09:00:00-03:00", "Trabalho na Cooperativa Norte."),
     msg(1, "cA", "2027-03-05T09:00:00-03:00", "Mudei: agora trabalho na Cooperativa Sul."),
     msg(2, "cC", "2027-03-06T09:00:00-03:00", "Trabalho na Cooperativa Norte.")],
    [claim("st09-c1", 0, "Trabalho na Cooperativa Norte.", ["ent:norte"], [[OWNER, "trabalha na", "ent:norte"]],
           current=False),
     claim("st09-c2", 1, "Trabalho na Cooperativa Sul.", ["ent:sul"], [[OWNER, "trabalha na", "ent:sul"]],
           op="revise", old="st09-c1", current=True)],
    [question("st09-q1", "n1", "2027-03-10T10:00:00-03:00", "Onde eu trabalho hoje?", "indispensavel",
              ["st09-c2"], ["ent:sul"], ["ent:norte"], False),
     question("st09-q2", "n1", "2027-03-10T10:02:00-03:00", "Onde eu trabalhava em março?", "indispensavel",
              ["st09-c1"], ["ent:norte"], ["ent:sul"], False, tool="search", known_at="2027-03-03T10:00:00-03:00",
              when="2027-03-03T10:00:00-03:00")],
    spur=[claim("st09-spur", 2, "Trabalho na Cooperativa Norte.", ["ent:norte"], [[OWNER, "trabalha na", "ent:norte"]])]))

# st10: correção pela ferramenta memory_update (sem extração da mensagem de correção)
st.append(story("st10-correcao-ferramenta", "stress", "família", "correcao", "",
    {OWNER: "Proprietário", "ent:lucia": "Tia Lúcia", "ent:recife": "Recife", "ent:natal": "Natal"},
    [msg(0, "c1", "2027-02-01T09:00:00-03:00", "Minha tia Lúcia mora em Recife."),
     msg(1, "cA", "2027-02-02T09:00:00-03:00", "Corrige: a tia Lúcia mora em Natal.")],
    [claim("st10-c1", 0, "Tia Lúcia mora em Recife.", ["ent:lucia", "ent:recife"],
           [["ent:lucia", "mora em", "ent:recife"]], current=False)],
    [question("st10-q1", "n1", "2027-02-03T10:00:00-03:00", "Onde mora a tia Lúcia?", "indispensavel", [],
              ["ent:natal"], ["ent:recife"], False)],
    forget_at=1, must_not=["Tia Lúcia mora em Recife."], forget_claim="st10-c1", action="update",
    update_text="Tia Lúcia mora em Natal."))


# Memória grande: afirmações de fundo do dono e de outras pessoas em volta de um alvo.
FIRST = ["Valdo", "Irene", "Osório", "Elza", "Tavinho", "Greta", "Nilo", "Sueli", "Dante", "Lurdes",
         "Otacílio", "Cleide", "Fabinho", "Marlene", "Pedrinho", "Zilda", "Aurélio", "Nívea", "Joaquim", "Bruna"]
MID = ["Lima", "Souza", "Farias", "Gomes", "Ribas", "Neves", "Castro", "Reis", "Viana", "Melo"]
LAST = ["Pinheiro", "Vasconcelos", "Machado", "Duarte", "Fagundes", "Sarmento", "Moraes", "Teixeira",
        "Lacerda", "Pimentel", "Furtado", "Brandão", "Cardoso", "Amaral", "Bezerra", "Tavares"]
PLACES = ["Vila Cajueiro", "Porto Arara", "Serra Magra", "Campo Jaburu", "Ilha Sabiá", "Vale Ipê", "Monte Anil",
          "Recanto Pitanga", "Lagoa Tatu", "Morro Sibipiruna", "Barra Canela", "Vila Ceibo", "Rio Piaçaba",
          "Jardim Gravatá", "Sítio Mangaba", "Praia Carnaúba", "Bairro Ubá", "Estância Umbu", "Vila Jatobá",
          "Ponta Araçá", "Cidade Murici", "Porto Bacuri", "Serra Angico", "Vila Sucupira", "Campo Ingá",
          "Lagoa Pequi", "Morro Cajá", "Vale Buriti", "Bairro Pajeú", "Ilha Jucá", "Vila Oiticica", "Recanto Imbuia",
          "Sítio Cambuí", "Praia Guajuvira", "Estância Mirindiba", "Barra Juçara", "Vila Pitomba", "Serra Cajuí",
          "Cidade Pequiá", "Jardim Imburana"]
WHEN = ["aos sábados", "nas manhãs", "à noite"]
HOBBIES = ["cozinhar", "caminhar à beira-mar", "ler romances", "tocar violão", "jogar xadrez", "nadar cedo",
           "fotografar pássaros", "montar quebra-cabeças"]


def person(i):
    return f"{FIRST[i % 20]} {MID[(i // 20) % 10]} {LAST[(i // 200) % 16]}"


def scale(n):
    sid = f"sc{n}-memoria-grande"
    target_msg = n // 2
    ents = {OWNER: "Proprietário", "ent:vera": "Vera Quintela", "ent:hosp": "Hospital Santa Luzia"}
    for k, p in enumerate(PLACES):
        ents[f"ent:lug{k}"] = p
    for k, h in enumerate(HOBBIES):
        ents[f"ent:hob{k}"] = h
    msgs, claims = [], []
    base = "2026-01-01T08:00:00-03:00"
    from datetime import datetime, timedelta
    t0 = datetime.fromisoformat(base)
    for i in range(n):
        at = (t0 + timedelta(minutes=i)).isoformat()
        conv = f"c{i // 40}"
        if i == target_msg:
            text = "A Vera Quintela trabalha no Hospital Santa Luzia."
            msgs.append(msg(i, conv, at, text))
            claims.append(claim(f"{sid}-alvo", i, "Vera Quintela trabalha no Hospital Santa Luzia.",
                                ["ent:vera", "ent:hosp"], [["ent:vera", "trabalha em", "ent:hosp"]]))
        elif i % 3 == 0:
            # Fato do dono único por mensagem: hobby, quando e lugar combinados (repetição seria deduplicada, não gravada).
            k = i % len(HOBBIES)
            when = WHEN[(i // 3) % len(WHEN)]
            place = PLACES[(i // 24) % len(PLACES)]
            fact = f"{HOBBIES[k]} {when} na {place}"
            text = f"Eu gosto de {fact}."
            msgs.append(msg(i, conv, at, text))
            claims.append(claim(f"{sid}-b{i}", i, f"O proprietário gosta de {fact}.", [f"ent:hob{k}"],
                                [[OWNER, "gosta de", f"ent:hob{k}"]]))
        else:
            p = f"ent:p{i}"
            ents[p] = person(i)
            lug = f"ent:lug{i % len(PLACES)}"
            text = f"Soube que {person(i)} mudou para {PLACES[i % len(PLACES)]}."
            msgs.append(msg(i, conv, at, text))
            claims.append(claim(f"{sid}-b{i}", i, f"{person(i)} mudou para {PLACES[i % len(PLACES)]}.",
                                [p, lug], [[p, "mudou para", lug]]))
    # Revisão da afirmação antiga no fim da história: o extrator precisa oferecer o alvo entre muitas afirmações.
    ents["ent:hospc"] = "Hospital Central"
    at_end = (t0 + timedelta(minutes=n)).isoformat()
    msgs.append(msg(n, "c" + str(n // 40), at_end, "A Vera Quintela mudou para o Hospital Central."))
    claims.append(claim(f"{sid}-revisao", n, "Vera Quintela trabalha no Hospital Central.", ["ent:vera", "ent:hospc"],
                        [["ent:vera", "trabalha em", "ent:hospc"]], op="revise", old=f"{sid}-alvo",
                        current=True))
    claims[[c["id"] for c in claims].index(f"{sid}-alvo")]["current"] = False
    qs = [question(f"{sid}-q1", "n1", (t0 + timedelta(minutes=n + 60)).isoformat(), "Onde trabalha a Vera Quintela?",
                   "indispensavel", [f"{sid}-revisao"], ["ent:hospc"], [OWNER, "ent:hosp"], False)]
    early = [c for c in claims if c["id"] == f"{sid}-b{1}"]
    if early:
        qs.append(question(f"{sid}-q2", "n1", (t0 + timedelta(minutes=n + 61)).isoformat(),
                           f"Para onde mudou {person(1)}?", "indispensavel", [f"{sid}-b1"],
                           [f"ent:lug{1 % len(PLACES)}"], [OWNER], False))
    return story(sid, "stress", "escala", str(n), "escala-memoria", ents, msgs, claims, qs)


st.append(scale(300))
st.append(scale(2000))

write("stress.jsonl", st)
print("counterfactual", len(keep_cf) + len(cf), "dev", len(dev), "long", len(longs), "stress", len(st))
