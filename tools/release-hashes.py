"""Write docs/release-hashes.md: SHA-256 and file details of every .exe/.dll in a release folder (for antivirus
false-positive reports and VirusTotal hash look-ups). Usage: python tools/release-hashes.py <release folder> <out.md>"""
import hashlib, os, subprocess, sys, json, datetime
folder, out = sys.argv[1], sys.argv[2]
rows = []
for root, _, files in os.walk(folder):
    for f in sorted(files):
        if f.lower().endswith(('.exe', '.dll')):
            p = os.path.join(root, f)
            h = hashlib.sha256(open(p, 'rb').read()).hexdigest()
            rows.append((os.path.relpath(p, folder), os.path.getsize(p), h))
ps = ("$d='%s'; Get-ChildItem $d -Recurse -Include *.exe,*.dll | ForEach-Object { [pscustomobject]@{ f=$_.FullName.Substring($d.Length+1); "
      "c=$_.VersionInfo.CompanyName; v=$_.VersionInfo.FileVersion; s=(Get-AuthenticodeSignature $_.FullName).Status.ToString() } } | ConvertTo-Json" % folder.rstrip('\\/'))
info = {i['f']: i for i in json.loads(subprocess.run(['powershell', '-NoProfile', '-Command', ps], capture_output=True, text=True).stdout)}
with open(out, 'w', encoding='utf-8', newline='\n') as o:
    o.write(f"# Tired's AI Monitor release files and SHA-256 hashes\n\nBuilt {datetime.date.today()} from the release folder `{os.path.basename(folder.rstrip(chr(92) + '/'))}`. ")
    o.write("Look up any hash at `https://www.virustotal.com/gui/file/<sha256>` (a look-up sends only the hash, not the file).\n\n")
    o.write("| File | Size | Maker | Version | Signed | SHA-256 |\n|---|---:|---|---|---|---|\n")
    for rel, size, h in rows:
        i = info.get(rel, {})
        o.write(f"| `{rel}` | {size:,} | {i.get('c') or ''} | {i.get('v') or ''} | {'yes' if i.get('s') == 'Valid' else 'no'} | `{h}` |\n")
print(len(rows), 'files ->', out)
