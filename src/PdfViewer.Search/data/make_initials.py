"""Regenerate initials.bin from Unicode 17.0.0 Unihan.zip. Offline build tool."""
from pathlib import Path
import sys, hashlib, unicodedata as u, zipfile
p=Path(sys.argv[1])
if hashlib.sha256(p.read_bytes()).hexdigest().upper()!="F7A48B2B545ACFAA77B2D607AE28747404CE02BAEFEE16396C5D2D7A8EF34B5E":
    raise ValueError("Input must be Unicode 17.0 Unihan.zip")
with zipfile.ZipFile(p) as z:
    lines=z.read('Unihan_Readings.txt').decode('utf-8').splitlines()
data=bytearray(0x34000)
for s in lines:
    if not s.startswith("U+"):continue
    code,field,value=s.split('\t')
    if field!='kMandarin':continue
    c=ord(u.normalize('NFD',value.strip().lower())[0])
    if ord('a')<=c<=ord('z'):data[int(code[2:],16)]=c
print('Mapped Han code points',sum(1 for c in data if c))
Path(__file__).with_name("initials.bin").write_bytes(data)
