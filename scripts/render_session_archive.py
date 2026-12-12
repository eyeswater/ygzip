# -*- coding: utf-8 -*-
"""把 DSH 会话 jsonl 渲染成可读档案：完整对话 + 提示词全集 + 工具调用清单。

数据结构（v4）：所有事件包在 data 里；system/assistant/tool 的用户可见内容
在 data.message.content（数组），reasoning 块单列；tool/call 在 data.message。
"""
import json, os, sys, datetime, re

SESSION_FILE = sys.argv[1]
OUT_DIR = sys.argv[2]
TZ = datetime.timezone(datetime.timedelta(hours=8))

def ts(ms):
    if not ms:
        return ""
    return datetime.datetime.fromtimestamp(ms / 1000, TZ).strftime("%Y-%m-%d %H:%M:%S")

def texts(content, want=("text",)):
    if isinstance(content, str):
        return content
    out = []
    for b in content or []:
        if isinstance(b, str):
            out.append(b)
            continue
        if not isinstance(b, dict):
            continue
        t = b.get("type")
        if t in want:
            v = b.get("text")
            if v:
                out.append(v)
        elif t == "image":
            out.append(f"[图片 {b.get('mimeType','?')}]")
    return "\n".join(out)

records = []
with open(SESSION_FILE, encoding="utf-8") as f:
    for line in f:
        line = line.strip()
        if not line:
            continue
        try:
            records.append(json.loads(line))
        except json.JSONDecodeError:
            pass

header = next((r for r in records if r.get("type") == "session"), {})
title = (next((r for r in records if r.get("type") == "session/title"), {}).get("data") or {}).get("title") or "YGZip 压缩软件项目会话"

user_msgs, sys_msgs, dev_msgs, asst_msgs, reasonings, tools, toolres = [], [], [], [], [], [], {}

for r in records:
    t, d, tm = r.get("type"), r.get("data") or {}, r.get("time")
    msg = d.get("message") or {}
    if t == "user/message":
        user_msgs.append((tm, texts(d.get("content"), ("text",))))
    elif t == "system/message":
        sys_msgs.append((tm, d.get("seq", r.get("seq")), texts(msg.get("content"), ("text",))))
    elif t == "developer/message":
        dev_msgs.append((tm, texts(msg.get("content"), ("text",))))
    elif t == "assistant/message":
        c = msg.get("content")
        asst_msgs.append((tm, texts(c, ("text",))))
        rz = texts(c, ("reasoning",))
        if rz.strip():
            reasonings.append((tm, rz))
    elif t == "tool/call":
        name = d.get("name") or msg.get("toolName") or msg.get("name") or "?"
        arg = d.get("arguments") or msg.get("arguments") or msg.get("args") or {}
        if isinstance(arg, str):
            try:
                arg = json.loads(arg)
            except json.JSONDecodeError:
                pass
        arg = json.dumps(arg, ensure_ascii=False)
        tools.append((tm, name, arg, d.get("callId") or msg.get("toolCallId") or msg.get("id")))
    elif t == "tool/result":
        cid = d.get("callId") or msg.get("toolCallId") or msg.get("callId")
        toolres[cid] = texts(msg.get("content"), ("text",))

# ---------- 1. 用户提示词全集 ----------
with open(os.path.join(OUT_DIR, "01-用户提示词全集.md"), "w", encoding="utf-8") as f:
    f.write(f"# 用户提示词全集（共 {len(user_msgs)} 条，逐字保存）\n\n")
    f.write(f"- 会话：`{header.get('id','')}`\n- 工作目录：`{header.get('cwd','')}`\n- 代理预设：`{header.get('agentPreset','')}`\n\n---\n\n")
    for i, (tm, txt) in enumerate(user_msgs, 1):
        f.write(f"## 第 {i} 条 · {ts(tm)}\n\n```text\n{txt}\n```\n\n")

# ---------- 2. 系统/开发者提示词（人物预设原文） ----------
with open(os.path.join(OUT_DIR, "02-系统提示词与人物预设-原文.md"), "w", encoding="utf-8") as f:
    f.write("# 系统提示词 / 开发者提示词 / 人物预设（原文存档）\n\n")
    f.write("> 下列内容是本次会话中模型实际收到的系统级与开发者级指令原文，逐字保存、未删改。\n")
    f.write("> 每当模型切换或上下文重排，系统会重发一份，所以会有多份内容相近的记录（按时序全部保留）。\n\n")
    for i, (tm, seq, txt) in enumerate(sys_msgs, 1):
        f.write(f"\n---\n\n## 系统提示词 #{i} · seq={seq} · {ts(tm)} · {len(txt)} 字符\n\n````text\n{txt}\n````\n")
    for i, (tm, txt) in enumerate(dev_msgs, 1):
        f.write(f"\n---\n\n## 开发者提示词 #{i} · {ts(tm)} · {len(txt)} 字符\n\n````text\n{txt}\n````\n")

# ---------- 3. 完整对话记录 ----------
def short(s, n=180):
    s = re.sub(r"\s+", " ", s).strip()
    return s[:n] + ("…" if len(s) > n else "")

with open(os.path.join(OUT_DIR, "03-完整对话记录.md"), "w", encoding="utf-8") as f:
    f.write(f"# 完整对话记录 · {title}\n\n")
    f.write(f"- 会话 ID：`{header.get('id','')}`\n- 工作目录：`{header.get('cwd','')}`\n- 代理预设：`{header.get('agentPreset','')}`\n")
    f.write(f"- 事件总数：{len(records)} ｜ 用户 {len(user_msgs)} 条 · 助手 {len(asst_msgs)} 条 · 工具调用 {len(tools)} 次\n\n")
    f.write("> 工具调用以 `⚙ 工具名 · 参数摘要` 形式插入时间线；完整参数与输出见 `05-原始事件流.jsonl`。\n\n---\n")

    tl = []
    for tm, txt in user_msgs: tl.append((tm or 0, 1, ("user", txt)))
    for tm, txt in asst_msgs: tl.append((tm or 0, 2, ("assistant", txt)))
    for tm, name, arg, cid in tools: tl.append((tm or 0, 3, ("tool", (name, arg))))
    tl.sort(key=lambda x: (x[0], x[1]))

    for tm, kind, payload in tl:
        if kind == 1:
            f.write(f"\n\n## 🧑 用户 · {ts(tm)}\n\n{payload[1]}\n")
        elif kind == 2:
            body = (payload[1] or "").strip()
            if not body:
                continue
            f.write(f"\n\n### 🤖 助手 · {ts(tm)}\n\n{body}\n")
        else:
            name, arg = payload[1]
            f.write(f"\n> ⚙ `{name}` · {short(arg, 150)}\n")

# ---------- 4. 工具调用清单 ----------
with open(os.path.join(OUT_DIR, "04-工具调用清单.csv"), "w", encoding="utf-8-sig") as f:
    f.write("序号,时间,工具,参数摘要,结果摘要\n")
    for i, (tm, name, arg, cid) in enumerate(tools, 1):
        res = short(toolres.get(cid, ""), 120).replace('"', "'")
        f.write(f'{i},{ts(tm)},{name},"{arg[:300].replace(chr(34), chr(39))}","{res}"\n')

# ---------- 5. 思维链存档（单独一份，供研究） ----------
with open(os.path.join(OUT_DIR, "05-助手思维链存档.md"), "w", encoding="utf-8") as f:
    f.write("# 助手内部推理（reasoning 块）存档\n\n")
    f.write("> 模型的思考过程不展示给用户，这里是本次会话的完整留存，仅供归档研究。\n\n")
    for i, (tm, txt) in enumerate(reasonings, 1):
        f.write(f"\n---\n\n### #{i} · {ts(tm)} · {len(txt)} 字符\n\n````text\n{txt}\n````\n")

print(f"会话 {header.get('id','?')}")
print(f"标题 {title}")
print(f"记录 {len(records)} / 用户 {len(user_msgs)} / 助手 {len(asst_msgs)} / 工具 {len(tools)} / 推理块 {len(reasonings)}")
print(f"系统提示词 {len(sys_msgs)} 份（字符数 {[len(s[2]) for s in sys_msgs]}），开发者 {len(dev_msgs)} 份")