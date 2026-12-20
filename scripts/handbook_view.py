# SPDX-License-Identifier: GPL-3.0-only
"""Offline reading view of the checked Markdown records. No external assets."""
import base64
from html import escape as h
import re


def inline(text):
    # Only support the small inline vocabulary used in the checked handbook.
    safe = h(text)
    safe = re.sub(r"\[([^]]+)\]\(([^)]+)\)", r'<a href="\2">\1</a>', safe)
    return re.sub(r"\x60([^\x60]+)\x60", r"<code>\1</code>", safe)


def prose(source):
    html = []
    for block in source.strip().split("\n\n"):
        if block.startswith("# "):
            continue
        if block.startswith("## "):
            html.append("<h3>" + inline(block[3:]) + "</h3>")
        elif block.startswith("- "):
            html.append("<ul>" + "".join("<li>" + inline(x) + "</li>" for x in block[2:].split("\n- ")) + "</ul>")
        elif block:
            html.append("<p>" + inline(block) + "</p>")
    return "".join(html)


def state_tag(state):
    tone = {"本机实测": "green", "自动通过": "blue", "已暂停": "clay"}.get(state, "amber")
    return f'<span class="state {tone}">{h(state)}</span>'


def entry(item):
    key = item["id"]
    details = "".join(
        f'<dt>{label}</dt><dd>{h(item[field])}</dd>'
        for label, field in (("使用要求", "task"), ("通过条件", "accept"), ("复现步骤", "case"),
                             ("验证记录", "finding"), ("后续工作", "todo")))
    return (f'<details class="entry" id="{key}" data-state="{h(item["state"])}">'
            f'<summary><span class="key">{key}</span><b>{h(item["title"])}</b>{state_tag(item["state"])}'
            '<span class="toggle" aria-hidden="true"></span></summary>'
            f'<dl>{details}</dl><div class="refs">'
            f'<a href="../{h(item["source"])}">源码 · {h(item["symbol"])}</a>'
            f'<a href="../{h(item["test"])}">验证 · {h(item["test_name"])}</a>'
            f'<a href="adr/{h(item["decision"])}">{h(item["adr"])}</a>'
            f'<a href="{h(item["basis"])}">原始依据</a>'
            f'<a href="evidence/{h(item["ref"])}.md">证据 · {h(item["ref"])}</a>'
            '</div></details>')


def render(model, icon):
    modules = model["modules"]
    entries = [row for m in modules for row in m["entries"]]
    states = dict.fromkeys(row["state"] for row in entries)
    options = "".join(f'<option>{h(s)}</option>' for s in states)
    index, groups = [], []
    for module in modules:
        name = h(module["title"])
        anchor = h(module["spec"].split(".")[0])
        index.append(f'<a href="#{anchor}">{name}</a>')
        groups.append(f'<section class="module" id="{anchor}"><div class="line">'
                      f'<h3>{name}</h3><a href="specifications/{h(module["spec"])}">验收细则</a></div>'
                      f'<p>{h(module["intro"])}</p>' + "".join(entry(i) for i in module["entries"]) + "</section>")
    timeline = "".join(f'<li><span>阶段{h(num)}</span><div><b>{h(goal)}</b><p>{inline(proof)}</p></div></li>'
                       for num, (goal, proof) in model["phases"].items())
    intro = "".join(f'<h3>{h(k)}</h3>{prose(body)}' for k, body in model["intro"])
    cover = base64.b64encode(icon).decode("ascii")
    return f"""<!doctype html>
<html lang="zh-CN"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="referrer" content="no-referrer">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; img-src data:; base-uri 'none'; form-action 'none'">
<meta name="records-sha256" content="{model['digest']}">
<title>LYPDF 软件策划与验收 · {h(model['revision'])}</title>
<style>{CSS}</style></head>
<body><a class="skip" href="#main">跳至正文</a>
<aside><div class="brand"><img alt="" src="data:image/png;base64,{cover}" width="38" height="38">
<div><b>LYPDF</b><span>研发手册</span></div>
<button id="menu" aria-expanded="false" aria-controls="navigation">目录</button></div>
<nav aria-label="手册目录" id="navigation">
<a href="#overview">本轮概览</a><a href="#requirements">需求与验收</a>
<div class="nested">{''.join(index)}</div>
<a href="#progress">进度与风险</a><a href="#scope">产品范围</a><a href="#rules">研发标准</a><a href="#revisions">修订记录</a>
</nav>
<div class="asidefoot"><a href="MASTER.md">Markdown 主稿</a><a href="evidence/README.md">验收证据索引</a></div></aside>
<main id="main"><div class="topbar"><div>LYPDF <span> / </span> {h(model['version'])} <span> / </span> {h(model['revision'])}</div>
<button id="print"><svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" aria-hidden="true"><path d="M6 9V3h12v6M6 17H3V9h18v8h-3M6 14h12v7H6zM16 12h2"/></svg>打印</button></div>
<section id="overview">
<div class="cover"><div><h1>软件策划与验收</h1><p>{h(model['lead'])}</p>
<div class="edition">修订于 <time>{h(model['day'])}</time> · {len(modules)} 个模块 · {len(entries)} 项需求</div></div>{PLAN}</div>
<div class="brief"><h2>本轮概览</h2>{prose(model['summary'])}</div></section>
<section id="requirements"><div class="line"><h2>需求与验收</h2><button id="expand">展开全部</button></div>
<div class="tools"><label class="search"><svg width="19" height="19" viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.7" aria-hidden="true"><circle cx="8" cy="8" r="5.7"/><path d="m12 12 5 5"/></svg>
<input aria-label="搜索需求" type="search" id="search" placeholder="搜索编号、功能、源码或验收记录"></label>
<select id="state" aria-label="按进度筛选"><option value="">全部进度</option>{options}</select>
<output id="count" aria-live="polite">共 {len(entries)} 项</output></div>
<div id="empty" hidden>没有匹配的需求。<button id="reset">清除筛选</button></div>
{''.join(groups)}</section>
<section id="progress"><h2>进度与风险</h2>{prose(model['risks'])}<ol>{timeline}</ol></section>
<section id="scope"><h2>产品范围</h2>{intro}</section>
<section id="rules"><h2>研发标准</h2>{prose(model['standards'])}</section>
<section id="revisions"><h2>修订记录</h2>{prose(model['changes'])}</section>
<footer>LYPDF · {h(model["revision"])} · {h(model["version"])}<a href="#overview">回到顶部</a></footer></main>
<script>{JS}</script></body></html>
"""


# Original plan inset. All linework is illustrative, independent of project drawings.
PLAN = """<svg class="plan" viewBox="0 0 370 220" fill="none" role="img" aria-label="建筑平面示意，标出门的开启方向和校审批注">
<defs><pattern id="grid" width="14" height="14" patternUnits="userSpaceOnUse"><path d="M14 0H0V14" stroke="#dedbe9" stroke-width=".8"/></pattern>
<pattern id="cut" width="4" height="4" patternUnits="userSpaceOnUse" patternTransform="rotate(45)"><path d="M0 0V4" stroke="#4c426c" stroke-width="1.6"/></pattern></defs>
<path fill="url(#grid)" d="M0 0H370V220H0z"/>
<g stroke="#8479a3" stroke-width=".85"><path d="M47 38V12m147 25V12m114 26V12M35 23H322M41 28l12-10m135 10 12-10m102 10 12-10M30 45H12m18 130H12M21 34v155m-5-138 10-12m-10 142 10-12"/>
<path stroke-dasharray="10 4 2 4" d="M47 33v170M194 32v171M308 33v170M25 45h315M25 175h315"/></g>
<g stroke="#41385d" stroke-width="1.6" fill="url(#cut)"><path d="M43 41h44v8H51v122h34v8H43zM148 41h89v8h-39v48h-8V49h-42zM281 41h31v138H166v-8h24v-32h8v32h106V49h-23zM85 171h32v8H85z"/></g>
<g stroke="#695c88" stroke-width="1.15"><path d="M87 43h61m-61 4h61m89-4h44m-44 4h44M118 176v-48m48 48a48 48 0 0 0-48-48M194 139h-42m42-42a42 42 0 0 0-42 42"/>
<path d="M63 61h64v35H63zM63 70h64m-58 9h21v12H69zm31 0h21v12h-21zM216 60h71v23h-71zM216 72h71m-56-12v23m17-23v23m17-23v23M219 148h63v9h-63z"/>
<circle cx="47" cy="204" r="10"/><circle cx="194" cy="204" r="10"/><circle cx="308" cy="204" r="10"/></g>
<g font-family="Segoe UI,sans-serif" font-size="11" fill="#51456b" text-anchor="middle"><text x="121" y="17">4800</text><text x="252" y="17">3600</text><text x="47" y="208">1</text><text x="194" y="208">2</text><text x="308" y="208">3</text></g>
<g stroke="#ac4439" stroke-width="2"><circle cx="181" cy="121" r="34"/><path d="M208 101 246 71h77"/><circle cx="337" cy="71" r="14" fill="#fffaf7"/></g>
<text x="337" y="75" font-family="Segoe UI,sans-serif" font-size="12" text-anchor="middle" fill="#a53c30">A</text></svg>"""

CSS = """
:root{font:16px/1.75 "Segoe UI","Microsoft YaHei UI","Microsoft YaHei",sans-serif;color:#262637;--violet:#584596;--ink:#272339;--dim:#626074;--rule:#dfdfe8;--tint:#efedf8;--rail:246px;font-variant-numeric:tabular-nums;scroll-padding-top:24px}
*{box-sizing:border-box}
body,h1,h2,h3,p,ul,ol,dl,dd{margin:0}
body{background:#fff}
::selection{background:#ded9f6}
a{color:var(--violet);text-underline-offset:4px;text-decoration-color:#b7acd7;overflow-wrap:anywhere}
a:hover{color:#3d2778;text-decoration-color:currentColor}
button,input,select{font:inherit;color:inherit;background:#fff;border:1px solid #cccad8;border-radius:6px}
button,select,summary{cursor:pointer}
button{padding:5px 13px;font-size:14px;font-weight:600}
button:hover{background:var(--tint)}
:focus-visible{outline:3px solid #775bbb;outline-offset:3px}
.skip{position:fixed;left:12px;top:-100px;background:white;padding:9px;z-index:9}
.skip:focus{top:10px}
aside{position:fixed;inset:0 auto 0 0;width:var(--rail);background:#f7f7fa;border-right:1px solid var(--rule);padding:28px 19px 24px;display:flex;flex-direction:column;overflow:auto;z-index:4}
.brand,.topbar,.line,.tools,.search,#print,footer{display:flex;align-items:center;gap:12px}
.brand{padding:0 9px 26px;line-height:1.3}
.brand b{display:block;font-size:21px;letter-spacing:.3px}
.brand span,.edition,.topbar,.asidefoot,output,footer{color:var(--dim);font-size:14px}
#menu{display:none}
nav a,.asidefoot a{display:block;text-decoration:none;color:#474458;padding:6px 13px;border-radius:5px;font-size:15px}
nav>a{font-weight:600;margin-top:4px}
.nested a{font-size:14px;padding-left:29px}
nav a:hover,.asidefoot a:hover{background:#eeedf4}
nav a[aria-current]{color:#4a3789;background:#e8e4f6;font-weight:650}
.asidefoot{padding-top:30px;margin-top:auto}
.asidefoot a{font-size:13px;color:var(--dim)}
main{max-width:1152px;margin-left:max(var(--rail),calc((100vw + var(--rail) - 1152px)/2));padding:0 clamp(30px,5vw,78px) 40px}
.topbar,.line,footer{justify-content:space-between}
.topbar{padding:25px 0 18px;border-bottom:1px solid var(--rule);font-weight:500}
.topbar span{padding:0 6px;color:#918ca2}
#print{gap:6px;color:var(--ink)}
.cover{display:grid;grid-template-columns:1.31fr 1fr;gap:5%;align-items:center;padding:37px 0;border-bottom:1px solid var(--rule)}
h1,h2,h3{color:var(--ink);line-height:1.38;font-weight:650}
h1{font-size:clamp(31px,3.1vw,45px);letter-spacing:-.04em}
h2{font-size:25px}
h3{font-size:19px}
.cover p{margin-top:16px;color:#514f62;line-height:1.86}
.edition{margin-top:19px;font-size:13px}
.plan{width:100%;height:auto}
.brief{padding:27px 0 5px}
.brief h2{font-size:20px}
section p,li{font-size:15px;line-height:1.9;color:#484657}
p,ul{margin-top:11px}
ul{padding-left:1.3em}
ul li+li{margin-top:7px}
li::marker{color:var(--violet)}
main>section:not(#overview){padding-top:32px;margin-top:21px;border-top:1px solid var(--rule)}
.tools{padding:20px 0 5px;flex-wrap:wrap}
.search{flex:1;min-width:230px;position:relative}
.search svg{position:absolute;left:13px;color:#6a657a}
input,select{height:43px;padding:6px 12px;font-size:15px}
input{width:100%;padding-left:42px;caret-color:var(--violet)}
input::placeholder{color:#746f82}
select{min-width:138px}
output{min-width:65px;text-align:right}
.module{margin-top:32px}
.module .line a{font-size:14px}
.module p{margin:9px 0 17px}
.entry{border-bottom:1px solid var(--rule)}
.entry:first-of-type{border-top:1px solid var(--rule)}
summary{display:grid;align-items:center;grid-template-columns:95px 1fr max-content 18px;gap:12px;padding:14px 12px;list-style:none}
summary::-webkit-details-marker{display:none}
summary:hover,details[open] summary{background:#f6f5fa}
summary b{font-weight:600}
.key{font:600 13px/1.5 Consolas,monospace;color:var(--violet);letter-spacing:.3px}
.toggle{width:8px;height:8px;border-right:1.6px solid #554f65;border-bottom:1.6px solid #554f65;transform:rotate(45deg);margin:0 auto 4px}
[open] .toggle{transform:rotate(225deg);margin-top:6px}
.state{font-size:13px;display:flex;align-items:center;gap:7px;font-weight:550;min-width:89px}
.state:before{content:"";width:7px;height:7px;border-radius:50%;background:currentColor}
.green{color:#18674f}.blue{color:#375592}.clay{color:#9b382c}.amber{color:#835a0d}
dl{display:grid;grid-template-columns:95px 1fr;gap:11px 12px;padding:20px 12px 15px;font-size:15px}
dd{overflow-wrap:anywhere}
dt{color:var(--dim);font-size:14px}
.refs{display:flex;flex-wrap:wrap;gap:5px 18px;font-size:13px;margin:0 12px 23px 119px}
#empty{padding:30px 0;color:var(--dim)}
#progress ol{padding:0;margin-top:23px;list-style:none}
#progress ol li{display:grid;grid-template-columns:98px 1fr;gap:8px;border-top:1px solid var(--rule);padding:15px 0}
ol span{color:var(--violet);font-size:14px}
ol p{margin-top:2px}
section>h3{margin-top:26px}
code{font:14px/1.65 Consolas,monospace;background:var(--tint);padding:1px 4px;overflow-wrap:anywhere}
footer{margin-top:60px;padding:22px 0;border-top:1px solid var(--rule)}
[hidden]{display:none!important}
@media(max-width:1080px){:root{--rail:207px}aside{padding-inline:12px}main{padding-inline:4vw}.cover{gap:18px;grid-template-columns:1.2fr 1fr}}
@media(max-width:820px){
:root{scroll-padding-top:76px}aside{position:sticky;top:0;width:100%;padding:0;border:0;border-bottom:1px solid var(--rule);overflow:visible}
.brand{padding:11px 5vw;gap:8px}.brand img{width:30px;height:30px}.brand b{display:inline;font-size:18px}.brand span{margin-left:10px}
#menu{display:block;margin-left:auto;padding:3px 12px}.asidefoot,nav{display:none}nav.open{position:absolute;display:block;top:100%;width:100%;max-height:73vh;background:#f7f7fa;border-bottom:1px solid var(--rule);overflow:auto;padding:0 5vw 14px}
main{margin:0;padding:0 5vw 20px}.topbar{padding:15px 0}.topbar span{padding:0 2px}
.cover{padding:24px 0}.cover p{margin-top:10px}.edition{margin-top:10px}.tools{gap:9px}
}
@media(max-width:600px){
.cover{display:block}.plan{display:block;margin:18px auto 0;width:80%;max-height:160px}
h1{font-size:30px}h2{font-size:22px}.topbar{font-size:12px}.search{flex-basis:100%}select{width:auto;flex:1}
summary{grid-template-columns:1fr max-content 14px;padding:10px 5px;gap:2px 7px}
.key{grid-column:1;font-size:12px}summary b{grid-column:1;line-height:1.5;font-size:15px}.state{grid-column:2;grid-row:1/3;min-width:0;font-size:12px}.toggle{grid-column:3;grid-row:1/3}
dl{display:block;padding:0 4px 12px}dt{margin:12px 0 3px;color:var(--violet)}.refs{margin:4px 4px 17px}
#progress ol li{grid-template-columns:60px 1fr}.module .line a{font-size:13px}#print{padding:3px 9px}
}
@media print{
@page{margin:14mm}
aside,.tools,.topbar,button,footer,.toggle,.skip,#empty{display:none!important}
main{max-width:none;margin:0;padding:0}h1{font-size:26pt}h2,h3,summary{break-after:avoid}
.entry{break-inside:avoid}.module[hidden],details[hidden],details:not([open])>*:not(summary){display:block!important}
body,section p,li,dl{font-size:10pt}.cover{padding:12px 0}.plan{max-height:140px}summary{padding:8px}
dl{gap:5px;padding:8px}.refs{margin:0 8px 10px}a{text-decoration:none}
}
"""

JS = r"""
const $=id=>document.getElementById(id);
const entries=[...document.querySelectorAll('.entry')], modules=[...document.querySelectorAll('.module')];
const links=[...document.querySelectorAll('nav a')];
const byName=new Map(entries.map(row=>[row,(row.closest('section').querySelector('h3').textContent+' '+row.textContent).toLowerCase()]));
function setExpand(){
  $('expand').textContent=entries.some(e=>!e.hidden&&!e.open)?'展开全部':'收起全部';
}
function filter(){
  const q=$('search').value.trim().toLowerCase().split(/\s+/);
  const state=$('state').value;
  for(const row of entries) row.hidden=!!((state&&row.dataset.state!==state)||!q.every(s=>byName.get(row).includes(s)));
  const n=entries.filter(e=>!e.hidden).length;
  for(const module of modules) module.hidden=!module.querySelector('.entry:not([hidden])');
  $('count').textContent='共 '+n+' 项';$('empty').hidden=!!n;$('expand').disabled=!n;
  setExpand();mark();
}
function clearFilter(){ $('search').value='';$('state').value='';filter(); }
function mark(){
  const current=links.filter(a=>!$(a.hash.slice(1)).hidden&&$(a.hash.slice(1)).getBoundingClientRect().top<=110).pop()||links[0];
  for(const link of links) if(link===current)link.setAttribute('aria-current','location');else link.removeAttribute('aria-current');
}
function menu(open){$('menu').setAttribute('aria-expanded',open);$('navigation').classList.toggle('open',open)}
$('menu').onclick=()=>menu(!$('navigation').classList.contains('open'));
for(const link of links)link.onclick=()=>{menu(false);if($(link.hash.slice(1)).hidden)clearFilter()};
$('search').oninput=filter;$('state').onchange=filter;
$('reset').onclick=()=>{clearFilter();$('search').focus()};
$('expand').onclick=()=>{const show=entries.some(e=>!e.hidden&&!e.open);for(const e of entries)if(!e.hidden)e.open=show;setExpand()};
for(const e of entries)e.ontoggle=setExpand;
$('print').onclick=()=>window.print();
let before;
window.addEventListener('beforeprint',()=>{before=entries.map(e=>e.open);for(const e of entries)e.open=true});
window.addEventListener('afterprint',()=>{if(before)entries.forEach((e,i)=>e.open=before[i]);before=null});
document.addEventListener('keydown',e=>{if(e.key==='Escape')menu(false)});
window.addEventListener('scroll',mark,{passive:true});
function jump(){const e=$(location.hash.slice(1));if(e&&e.classList.contains('entry')){clearFilter();e.open=true;e.scrollIntoView()}}
window.addEventListener('hashchange',jump);filter();jump();
"""
