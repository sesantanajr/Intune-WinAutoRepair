#!/usr/bin/env python3
"""Fill docs/design/cmtrace.html with REAL entries from a WinAutoRepair.log and render docs/images/screens/cmtrace.png.

Usage: python3 docs/design/render-cmtrace.py <WinAutoRepair.log> [--start REGEX] [--rows N]

The log comes from a real run (for example the winautorepair-logs artifact of the CI end-to-end job).
Rendering uses the same headless Chromium as render.sh (CHROME=... to override).
"""
import argparse
import glob
import html
import os
import re
import subprocess
import sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..'))
TEMPLATE = os.path.join(ROOT, 'docs', 'design', 'cmtrace.html')
OUT = os.path.join(ROOT, 'docs', 'images', 'screens', 'cmtrace.png')
LINE = re.compile(r'<!\[LOG\[(?P<msg>.*?)\]LOG\]!><time="(?P<time>[0-9:.]+)[+-]\d+" date="(?P<date>[0-9-]+)" '
                  r'component="(?P<comp>[^"]*)" context="[^"]*" type="(?P<type>\d)" thread="(?P<thread>\d+)"')


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('log')
    ap.add_argument('--start', default=r'maintenance started \| reason: Resume')
    ap.add_argument('--rows', type=int, default=16)
    a = ap.parse_args()

    entries = []
    with open(a.log, encoding='utf-8-sig', errors='replace') as f:
        for raw in f:
            m = LINE.search(raw)
            if m and not m.group('msg').startswith('  >'):  # tool output lines stay in the DISM/SFC logs
                entries.append(m.groupdict())
    start = next((i for i, e in enumerate(entries) if re.search(a.start, e['msg'])), None)
    if start is None:
        sys.exit(f'no entry matches --start {a.start!r}')
    # Show the service start just before the cycle when it is there
    if start > 0 and 'service started' in entries[start - 1]['msg']:
        start -= 1
    rows = entries[start:start + a.rows]
    summary = next((e for e in rows if e['msg'].startswith('Summary:')), rows[-1])

    body = []
    for e in rows:
        cls = ' class="selected"' if e is summary else (' class="warn"' if e['type'] in ('2', '3') else '')
        mm, dd, yyyy = e['date'].split('-')
        t = int(e['thread'])
        body.append(f'        <tr{cls}>\n          <td>{html.escape(e["msg"])}</td>\n          <td>{html.escape(e["comp"])}</td>\n'
                    f'          <td>{mm}/{dd}/{yyyy} {e["time"]}</td>\n          <td>{t} (0x{t:04X})</td>\n        </tr>')
    warns = sum(1 for e in rows if e['type'] == '2')
    errors = sum(1 for e in rows if e['type'] == '3')

    page = open(TEMPLATE, encoding='utf-8').read()
    page = re.sub(r'(<tbody>\n).*?(\s*</tbody>)', lambda m: m.group(1) + '\n'.join(body) + m.group(2), page, flags=re.S)
    kind = {'1': 'Information', '2': 'Warning', '3': 'Error'}[summary['type']]
    page = re.sub(r'<div class="details-hdr">.*?</div>',
                  f'<div class="details-hdr">Entry Details — file="WinAutoRepair.exe" (context="SYSTEM" · type="{summary["type"]}" {kind} · Component="{html.escape(summary["comp"])}")</div>',
                  page, flags=re.S)
    page = re.sub(r'<div class="details-body">.*?</div>',
                  f'<div class="details-body">{html.escape(summary["msg"])}\nExported next to it: WinAutoRepair-DISM.log · WinAutoRepair-SFC.log · WinAutoRepair-Summary.json</div>',
                  page, flags=re.S)
    page = re.sub(r'\d+ entries shown · \d+ error\(s\), \d+ warning\(s\)', f'{len(rows)} entries shown · {errors} error(s), {warns} warning(s)', page)
    with open(TEMPLATE, 'w', encoding='utf-8') as f:
        f.write(page)

    chrome = os.environ.get('CHROME') or sorted(glob.glob(os.path.expanduser(
        '~/.cache/ms-playwright/chromium_headless_shell-*/chrome-headless-shell-linux64/chrome-headless-shell')))[-1]
    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    subprocess.run([chrome, '--headless', '--no-sandbox', '--disable-gpu', '--hide-scrollbars', '--window-size=1180,640',
                    '--force-device-scale-factor=1', f'--screenshot={OUT}', 'file://' + TEMPLATE],
                   check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    print(f'{len(rows)} entries -> {os.path.relpath(OUT, ROOT)}')


if __name__ == '__main__':
    main()
