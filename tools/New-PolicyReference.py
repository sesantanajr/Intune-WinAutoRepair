#!/usr/bin/env python3
"""Gera docs/POLICIES.md a partir de ADMX/WinAutoRepair.admx + ADMX/pt-BR/WinAutoRepair.adml.

Uso: python3 tools/New-PolicyReference.py
"""
import re
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
NS = {"p": "http://schemas.microsoft.com/GroupPolicy/2006/07/PolicyDefinitions"}
ROOTKEY = "Software\\Policies\\WinAutoRepair"

admx = ET.parse(ROOT / "ADMX" / "WinAutoRepair.admx").getroot()
adml = ET.parse(ROOT / "ADMX" / "pt-BR" / "WinAutoRepair.adml").getroot()
adml_en = ET.parse(ROOT / "ADMX" / "en-US" / "WinAutoRepair.adml").getroot()

def strings(doc):
    return {s.get("id"): (s.text or "") for s in doc.iterfind(".//p:stringTable/p:string", NS)}

S = strings(adml)
S_EN = strings(adml_en)
PRES = {p.get("id"): p for p in adml.iterfind(".//p:presentationTable/p:presentation", NS)}

def ref(text, kind="string"):
    m = re.match(r"\$\(%s\.([^)]+)\)" % kind, text or "")
    return m.group(1) if m else None

def esc(t):
    return (t or "").replace("|", "\\|").replace("\n", " ").strip()

cats = {c.get("name"): c for c in admx.iterfind(".//p:categories/p:category", NS)}
order = [c for c in cats if c != "WAR_Root"]

out = []
out.append("# Referência das políticas (ADMX/ADML)\n")
out.append("> Gerado automaticamente por `tools/New-PolicyReference.py` a partir de `ADMX/WinAutoRepair.admx` e `ADMX/pt-BR/WinAutoRepair.adml`.\n")
out.append("Todas as políticas ficam em **Configuração do Computador > Modelos Administrativos > %s** e gravam em `HKLM\\%s`.\n" % (S["WAR_Root"], ROOTKEY))
out.append("No Intune elas aparecem com os textos em inglês (o Intune aceita somente ADML en-US); o nome em inglês de cada política está indicado abaixo.\n")
out.append("**Convenção:** *Não configurada* = valor padrão do mecanismo. *Desabilitada* = remove os valores (para DISM, SFC, Limpeza de Disco e Limpeza estendida: desliga a etapa).\n")

for cat in order:
    out.append("\n## %s\n" % S[ref(cats[cat].get("displayName"))])
    for pol in admx.iterfind(".//p:policies/p:policy", NS):
        if pol.find("p:parentCategory", NS).get("ref") != cat:
            continue
        name = S[ref(pol.get("displayName"))]
        name_en = S_EN[ref(pol.get("displayName"))]
        key = pol.get("key")
        rel = key[len(ROOTKEY):].lstrip("\\")
        out.append("\n### %s\n" % name)
        out.append("*Intune (en-US):* **%s** &nbsp;·&nbsp; *ID:* `%s` &nbsp;·&nbsp; *Chave:* `HKLM\\%s`\n" % (name_en, pol.get("name"), key))
        explain = S[ref(pol.get("explainText"))]
        first = explain.strip().split("\n\n")[0]
        out.append("%s\n" % first.strip())
        rows = []
        if pol.get("valueName"):
            rows.append(("`%s`" % pol.get("valueName"), "REG_DWORD", "1 = Habilitada, 0 = Desabilitada", "—", "Estado da política"))
        pres_id = ref(pol.get("presentation"), "presentation")
        pres = PRES.get(pres_id)
        labels, defaults = {}, {}
        if pres is not None:
            for ctl in pres:
                rid = ctl.get("refId")
                if not rid:
                    continue
                tag = ctl.tag.split("}")[1]
                if tag == "textBox":
                    lab = ctl.find("p:label", NS)
                    labels[rid] = lab.text if lab is not None else ""
                    dv = ctl.find("p:defaultValue", NS)
                    defaults[rid] = (dv.text if dv is not None and dv.text else "(vazio)")
                else:
                    labels[rid] = ctl.text or ""
                    if tag == "checkBox":
                        defaults[rid] = "1 (marcado)" if ctl.get("defaultChecked") == "true" else "0"
                    elif tag == "decimalTextBox":
                        defaults[rid] = ctl.get("defaultValue", "")
                    elif tag == "dropdownList":
                        defaults[rid] = ("idx", int(ctl.get("defaultItem", "0")))
        elements = pol.find("p:elements", NS)
        if elements is not None:
            for el in elements:
                tag = el.tag.split("}")[1]
                eid = el.get("id")
                vname = el.get("valueName")
                if tag == "boolean":
                    typ, values = "REG_DWORD", "1 / 0"
                elif tag == "decimal":
                    typ, values = "REG_DWORD", "%s – %s" % (el.get("minValue"), el.get("maxValue"))
                elif tag == "text":
                    typ, values = "REG_SZ", "texto (até %s)" % el.get("maxLength", "")
                elif tag == "enum":
                    typ = "REG_DWORD"
                    items = []
                    for it in el.iterfind("p:item", NS):
                        v = it.find("p:value/p:decimal", NS).get("value")
                        items.append("%s = %s" % (v, S[ref(it.get("displayName"))]))
                    values = "<br>".join(items)
                else:
                    typ, values = tag, ""
                d = defaults.get(eid, "")
                if isinstance(d, tuple):
                    its = list(el.iterfind("p:item", NS))
                    d = its[d[1]].find("p:value/p:decimal", NS).get("value")
                rows.append(("`%s`" % vname, typ, values, esc(str(d)), esc(labels.get(eid, ""))))
        if rows:
            out.append("\n| Valor | Tipo | Valores | Padrão | Opção |\n|---|---|---|---|---|")
            for r in rows:
                out.append("| %s | %s | %s | %s | %s |" % r)
        out.append("")

(ROOT / "docs" / "POLICIES.md").write_text("\n".join(out) + "\n", encoding="utf-8")
print("docs/POLICIES.md gerado")
