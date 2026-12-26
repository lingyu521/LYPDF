"""Offline Windows x64 regression. Requires .NET 10 SDK and Pillow."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
from PIL import Image

def fixture(path, registered, rotation, count=5):
    fields = " ".join(f"{6+i} 0 R" for i in range(count))
    form = f"/AcroForm << /Fields [{fields}] >>" if registered else ""
    objects = [f"<</Type/Catalog/Pages 2 0 R {form}>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>",
               f"<</Type/Page/Parent 2 0 R/MediaBox[0 0 600 400]/CropBox[50 40 550 340]/Rotate {rotation}/Resources<<>>/Annots[{fields}]>>"]
    stream = "/A gs 1 0 0 rg 0 0 60 60 re f"
    objects += [f"<</Type/XObject/Subtype/Form/BBox[0 0 60 60]/Resources<</ExtGState<</A 5 0 R>>>>/Length {len(stream)}>>\nstream\n{stream}\nendstream",
                "<</Type/ExtGState/ca 0.5>>"]
    for i,flags in enumerate(([4,0,36,6,5]+[4]*count)[:count]):
        x = 70 + i*100
        objects.append(f"<</Type/Annot/Subtype/Widget/FT/Sig/T(S{i})/P 3 0 R/F {flags}/Rect[{x} 200 {x+60} 260]/AP<</N 4 0 R>>/V {6+count+i} 0 R>>")
    objects += [f"<</Type/Sig/Filter/Adobe.PPKLite/ByteRange[0 1 3 1]/Contents<{i+1:04x}>>>"
                for i in range(count)]
    pdf = b"%PDF-1.7\n"
    entries = "0000000000 65535 f \n"
    for i,obj in enumerate(objects,1):
        entries += f"{len(pdf):010} 00000 n \n"
        pdf += f"{i} 0 obj\n{obj}\nendobj\n".encode()
    n = len(objects)+1
    path.write_bytes(pdf+f"xref\n0 {n}\n{entries}trailer\n<</Size {n}/Root 1 0 R>>\nstartxref\n{len(pdf)}\n%%EOF\n".encode())

def verify(image, turn, printing, gray):
    # Two 60 x 60 appearances inside the 500 x 300 crop. Also catch stray
    # appearances away from sampled centres and gaps at print tile boundaries.
    total = image.width * image.height
    ink = total - image.getchannel("G").histogram()[255]
    if abs(ink / total - 2*60*60/(500*300)) > .002:
        raise ValueError((name, "unexpected painted area", ink, total))
    for i in range(5):
        x,y = (i+.5)/5, 110/300
        for _ in range(turn%4):
            x,y = 1-y,x
        rgb = image.getpixel((int(x*image.width),int(y*image.height)))
        visible = i in ((0,2) if printing else (0,1))
        if not visible:
            ok = min(rgb)>248
        elif gray:
            ok = max(rgb)-min(rgb)<=1 and 145<=rgb[0]<=185
        else:
            ok = rgb[0]>248 and all(120<=v<=135 for v in rgb[1:])
        if not ok:
            raise ValueError((name,i,rgb,visible))

parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument("candidate",type=Path)
parser.add_argument("output",type=Path)
parser.add_argument("--render-only",action="store_true",help="For older engines without the bulk inventory API")
args=parser.parse_args()
out=args.output.resolve()
bin_dir=args.candidate.resolve()
if out == bin_dir or bin_dir in out.parents:
    parser.error("Keep evidence outside the candidate")
out.mkdir(parents=True)
env={k:v for k,v in os.environ.items() if not k.upper().startswith("LYPDF_")}
env.update(DOTNET_GENERATE_ASPNET_CERTIFICATE="false",DOTNET_CLI_TELEMETRY_OPTOUT="1")
for key,folder in dict(USERPROFILE="user",LOCALAPPDATA="user/AppData/Local",APPDATA="user/AppData/Roaming",
                       TEMP="tmp",TMP="tmp",DOTNET_CLI_HOME="user").items():
    (out/folder).mkdir(exist_ok=True,parents=True)
    env[key]=str(out/folder)
shutil.copyfile(Path(__file__).with_name("SignatureOutputProbe.cs"),out/"Program.cs")
(out/"Probe.csproj").write_text("""<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup><TargetFramework>net10.0-windows</TargetFramework><OutputType>Exe</OutputType>
<ImplicitUsings>enable</ImplicitUsings><UseAppHost>false</UseAppHost><NuGetAudit>false</NuGetAudit>
<RestoreSources>$(MSBuildProjectDirectory)</RestoreSources></PropertyGroup>
<ItemGroup><Reference Include="PdfViewer.Core"><HintPath>$(Reader)/PdfViewer.Core.dll</HintPath></Reference>
<Reference Include="PdfViewer.Services"><HintPath>$(Reader)/PdfViewer.Services.dll</HintPath></Reference>
</ItemGroup></Project>""")
subprocess.run(["dotnet","build","-p:ImportDirectoryBuildProps=false","-p:ImportDirectoryBuildTargets=false","-p:Reader="+str(bin_dir),"-v:q"],cwd=out,env=env,check=True)
cases={}
for registered,rotation in [(False,0),(False,90),(True,180),(True,270)]:
    path=out/f"sample-{rotation}.pdf"
    fixture(path,registered,rotation)
    cases[path]=(rotation//90,path.read_bytes())
limits=[]
if not args.render_only:
    for count in (256,257):
        path=out/f"limit-{count}.pdf"
        fixture(path,True,0,count)
        limits.append(path)
mode="render-only" if args.render_only else "inventory"
subprocess.run(["dotnet",out/"bin/Debug/net10.0-windows/Probe.dll",bin_dir,mode,*cases,*limits],cwd=out,env=env,check=True)
checked=[]
for path,(turn,original) in cases.items():
    if path.read_bytes()!=original:
        raise ValueError("Source changed")
    for file in sorted(out.glob(path.name+".*")):
        name=file.name
        if file.suffix==".png":
            image=Image.open(file).convert("RGB")
            verify(image,turn,False,False)
        else:
            tag,w,h=name.split(".")[-4:-1]
            image=Image.frombytes("RGB",(int(w),int(h)),file.read_bytes(),"raw","BGRX")
            printing="-" in tag
            verify(image,turn+(int(tag.split("-")[1]) if printing else 0),printing,tag.endswith("True"))
        checked.append(name)
if len(checked)!=48:
    raise ValueError(len(checked))
report=dict(mode=mode,checked=checked,hashes={n:hashlib.sha256((bin_dir/n).read_bytes()).hexdigest()
            for n in ["LYpdfium.dll","LYPDF.WinUI.dll","PdfViewer.Core.dll","PdfViewer.Services.dll"]})
(out/"result.json").write_text(json.dumps(report,indent=2))
print("SIGNATURE_OUTPUT_OK",mode,len(checked))
