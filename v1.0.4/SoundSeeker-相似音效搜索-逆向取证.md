# SoundSeeker 1.1.8 · 「按音色/语义找相似音效」逆向取证

> **本文来历**：2026-12-06 20:13 第一版曾被同名覆盖（覆盖后的空骨架已备份到
> `.trash\20261206-ss取证-骨架备份\`）。现由逆向会话重新输出正文，并吸收骨架版本里已测好的对照数据（附录 B）。
> **取证对象**：`C:\Users\22846\AppData\Local\SoundSeeker\versions\1.1.8\`（Tauri v2 + Rust，构建 commit `e293962`）
> **取证方式**：从 `SoundSeekerApp.exe` 还原 265 个前端文件（HTML/CSS/JS/JSON）后逐文件检索 + 二进制字符串定位 + 磁盘实测字节数
> **填写口径**：每条给「结论 + 证据」；证据写清 类名/方法名/字符串常量/文件名与字节数/hash；拿不准就写「未确认」，找不到就写「没找到」

---

## 0. 结论速览

| 问题 | 一句话结论 |
|---|---|
| 有没有这个功能 | **有**。三条入口（右键「Find similar sounds」/ 详情栏按钮 / 波形 Ctrl+点击或选区「Find similar by sound」），后端 `search_similar`、`search_audio`、`search_audio_by_path` |
| 用什么模型 | **LAION CLAP stock**：音频塔 `clap_audio_encoder_f32.onnx` 123,863,240 B（manifest 记 122,465,208 B）、文本塔 `clap_text_encoder_f16.onnx` 254,294,869 B，另有 UCS 分类器 4.7 MB |
| 怎么跑的（算力） | Rust **进程内** onnxruntime（`onnxruntime.dll` 17,328,152 B）；`CPUExecutionProvider` 默认，`CUDAExecutionProvider` 可选（NVIDIA 组件另发），**无 DirectML**；无独立服务 |
| 特征怎么算 | **10 s / 48 kHz 原始波形**（`input_shape [1,480000]`）直接进模型，mel 等参数在图内；`crop=loudest-10s-repeatpad`、`region_merge_gap0.1s_no_vad`；输出 **512 维 + L2 归一** |
| 索引怎么存 | 每库一套 sidecar：`vectors.bin` + `meta.json` + `regions.emb` + `db/soundseeker.db`；**暴力内积**（`hnsw`/`faiss`/`cosine` 字符串 0 次），`rayon` + `ps_split` 分片 |
| 速度量级 | 内置**三阶段渐进**（scan → metadata → semantic，免费档只 2 步），语义可 `deferred` / `backfill`、可暂停续跑；本机 `ingest_extract=8 / sessions=4 / intra_threads=3`、解码缓存 1536 MB；**未找到**任何内嵌耗时基准 |

---

## 1. 有没有这个功能

**有。三条入口 + 一个独立搜索类型（`searchKind` = `"similar"` / `"audio"`）。**

### 1.1 UI 入口

| 入口 | 触发 | 代码位置 |
|---|---|---|
| 结果表右键菜单 | 「Find similar sounds」→ `searchSimilar(id)` | `js/table.js`（菜单项 key `sfx.ctx.find_similar`） |
| 详情栏按钮 `#btnSearchSimilar` | 「查找相似音效」 | `js/detail.js`（`sfx.detail.btn.find_similar`） |
| 波形 Ctrl+点击 / 拖选区 | 「Find similar by sound」 | `js/player.js`：`searchSimilarToSelection(start, end)` |
| 结果区泳道/树节点 | 新 `searchKind`，标题「Similar search」 | `js/search.js`：`vectorRowsInScope(tab, scope, ...)` |

选区规则：选区时长 < `MIN_SIMILAR_REGION_SEC` → **退回整文件搜索**（`js/player.js`）。

### 1.2 英文原文（`data/i18n/en.js`，可直接引用）

```
sfx.ctx.find_similar            = "Find similar sounds"
sfx.detail.btn.find_similar     = "Find similar sounds"        （中文：查找相似音效）
playback.similar.feature_name   = "Find similar by sound"
search.audio_to_audio.title     = "Find similar-sounding files in your library"
search.similar.label            = "Similar search"
search.tree.kind.audio          = "Search by Sound"
search.tree.kind.similar        = "Similar"
```

### 1.3 后端命令（Tauri IPC，前端直调）

| 命令 | 参数 | 用途 |
|---|---|---|
| `search_similar` | `{ fileId, excludeSelf, complete }` | 用库内已有素材的向量找相似 |
| `search_audio` | `{ audioBytes, fileName, minScore:null, complete:true }` | 用上传/拖入音频的字节找相似 |
| `search_audio_by_path` | `{ path, minScore:null, complete:true }` | 用本地路径找相似（先 `pick_audio_search_file` 选文件） |
| `pick_audio_search_file` | `{ locale }` | 系统文件选择框 |
| `render_selection_wav_bytes` | `{ filePath, startSecs, endSecs }` | 把波形选区渲成 WAV，供"按选区找相似" |

结果取回与文本搜索共用同一套分页/快照：`search_result_page` / `resolve_snapshot`（`js/search-membership.js`）。

### 1.4 付费门控

`js/search.js` 的 `_audioSearchLocked()`：profile 非 `lan` 且 `hasFeature("audio_search")` 为假 → `showUpgradeModal`；
文案 `playback.similar.upgrade_required` = "Finding similar by sound requires Personal or Enterprise."

---

## 2. 用什么模型

### 2.1 磁盘实测（`models/onnx/quantized/`；`components/` 下有同份拷贝）

| 文件 | 字节 | 说明 |
|---|---|---|
| `clap_audio_encoder_f32.onnx` | **123,863,240** | 音频塔（找相似主力） |
| `clap_text_encoder_f16.onnx` | 254,294,869 | 文本塔（文本语义 / 听感镜子） |
| `ucs_classifier_f32.onnx` | 4,710,098 | UCS 分类器 |
| `ucs_classifier_labels.json` | 40,385 | 分类标签 |
| `tokenizer/roberta-base/tokenizer.json` | 1,355,863 | 分词器 |
| `tokenizer/roberta-base/vocab.json` | 898,823 | 词表 |
| `tokenizer/roberta-base/merges.txt` | 456,318 | BPE 合并 |
| `tokenizer/roberta-base/config.json` | 481 | 分词器配置（另有 25 B 的 `tokenizer_config.json`） |
| `listening_mirror/pool_vectors.npy` | 1,542,272 | `753 × 512` float32 的 UCS 语义原型池 |
| `listening_mirror/pool_meta.json` | 12,564 | 原型池元数据 |
| `listening_mirror/ucs_dictionary.json` | 644,951 | UCS 中英词典 |

### 2.2 exe 内嵌的模型 manifest（原文，逐字）

```json
{
  "embedding_space_id": "clap-stock-630k-audioset",
  "feature": "clap_stock_512_l2norm_region_concat@32k",
  "preprocess": "region_merge_gap0.1s_no_vad",
  "checkpoint_sha256": "8053c9775516af2f4902e1e8281e356cc1bf7a85e8b761908170767b77c3f037",
  "model_sha256": "b4739300d3a9c3a8a92ea5fd31b3b58396e442e35cc9be505c2a76bf25d57f91",
  "model_size": 122465208,
  "input_shape": [1, 480000],
  "output_shape": [1, 512],
  "sample_rate": 48000,
  "model_file": "clap_stock_audio_encoder_f32.onnx",
  "crop": "loudest-10s-repeatpad",
  "license": "CC0-1.0 (LAION CLAP pretrained weights)",
  "license_source": "https://github.com/LAION-AI/CLAP"
}
```

要点：
- 是 **LAION CLAP stock 空间**（`clap-stock-630k-audioset`），不是自研表示。
- `model_size` 122,465,208 与磁盘 123,863,240 **不是同一份文件**（前者是 stock 权重，后者应是合并 LoRA 后的导出），IO 形状一致。
- `feature` 里的 `@32k` 含义**未确认**（可能是目标采样率或上下文长度），按原文保留。
- 另有字符串 `clap-lora-v3` → 还存在一个 **LoRA 合并空间**（听感镜子/文本语义路径），两套空间并存。

---

## 3. 推理怎么跑

| 项 | 事实 | 证据 |
|---|---|---|
| 运行库 | onnxruntime（Rust `ort` 绑定），`onnxruntime.dll` **17,328,152 B** 随包 | 安装目录 dll 字节数；exe 里 `onnxruntime` 出现 12 次 |
| 执行提供者 | `CPUExecutionProvider` + `CUDAExecutionProvider`；**无 DirectML** | exe 字符串计数：CUDA=2、CPU=1、DirectML=0 |
| 缺 feature 时 | 原文 "The execution provider could not be registered because its corresponding Cargo feature is not enabled." | exe 字符串 |
| GPU 独立组件 | 是：`js/gpu-settings.js` 走 `gpu_accel_state`，下载 NVIDIA CUDA 运行时，弹 `docs.nvidia.com/cuda/eula` | 字段 `nvidia_present / runtime_installed / verified / enabled / active / verify_failed` |
| GPU 降级 | 有：非 NVIDIA 或组件未装 → 回落 CPU（`active=false`） | 同上 + `CPUExecutionProvider` |
| 是否独立服务/子进程 | **不是**，推理在 Rust 主进程内 | 无推理服务端口；`clap_preview_*` 只是预览会话命令 |
| 并行 | `rayon` 并行迭代；`TOKENIZERS_PARALLELISM` | exe 字符串 |
| 线程/并发配置 | `ingest_extract / ingest_sessions / ingest_intra_threads`，本机实测 **8 / 4 / 3** | `app.log` 的 `event=session_env` |
| 批大小 | **没找到** `batch_size` 字符串（写死在代码里） | exe 字符串 `batch_size` = 0 次 |

> 结论：**进程内 onnxruntime；CPU 默认可用，NVIDIA 可选加速，其它显卡走 CPU**；并发靠"8 路解码 + 4 会话 + intra=3"。

---

## 4. 特征怎么算

| 项 | 值 | 证据 |
|---|---|---|
| 采样率 | **48,000 Hz** | manifest `"sample_rate": 48000` |
| 单声道 | 是（输入通道维为 1） | `input_shape [1, 480000]` |
| 取多长 | **10 秒** = 480,000 采样点 | 同上 |
| 怎么取 | **取最响的 10 秒**；不足 10 秒**重复填充**（`repeatpad`，按命名推断为重复音频而非补静音） | `"crop": "loudest-10s-repeatpad"` |
| 是否重采样 | 是（统一到 48 kHz 再喂模型） | 同上 + 截断字符串 `sample_rate_redur…` |
| 区域处理 | 先切声音段，**间隔 0.1 s 内合并**，**不做 VAD** | `"preprocess": "region_merge_gap0.1s_no_vad"` |
| mel 参数 | **应用层没有**：`n_mels`=0、`n_fft`=0；`hop_length` 仅出现在听感镜子的可视化结构（`frame_length/hop_length`） | exe 字符串计数；`Spectrum/Viz` 结构体 |
| 归一化 | **L2 归一** | `feature: clap_stock_512_l2norm_...` |
| 输出维度 | **512** | `"output_shape": [1, 512]` |

> `input_shape` 是**原始波形**，因此 mel / n_fft / hop / fmin / fmax **全在 ONNX 图内部**，应用层既拿不到也不需要给。
> `region_concat` = 一条素材可能由**多段区域向量拼接/汇总**，这也是索引里存在 `regions.emb` 的原因。

**选区链路**：波形选区 → `render_selection_wav_bytes{filePath,startSecs,endSecs}` → WAV → `search_audio{audioBytes,...}`（同一套 10 s/48 k 预处理）。

---

## 5. 索引怎么存

| 项 | 事实 | 证据 |
|---|---|---|
| 位置 | 跟着库的 `index_root` 走（每库一套），不是全局单文件 | `SOUNDSEEKER_SEARCH_DB = db/soundseeker.db`；`index_location.json.tmp` |
| 文件构成 | `vectors.bin`（向量）+ `meta.json`（元数据）+ `regions.emb`（区域向量）+ `db/soundseeker.db`（SQLite） | exe 字符串 |
| 附带 | `soundseeker-index-copy.json`（索引拷贝/迁移）、`.artwork`（封面缓存） | exe 字符串 |
| 结构 | **没有 ANN**：`hnsw` / `faiss` / `cosine` 各 0 次 → **暴力内积** | exe 字符串计数 |
| 并行 | `rayon` + 分片字段 `rows_total / rs_total / ps_split` | exe 字符串 |
| 单文件 or 每素材一条 | 二进制平铺（`vectors.bin`）+ 元数据表；**每条素材可能对多段区域向量** | `regions.emb` + `region_concat` |
| 体量估算 | 512 × f32 = 2 KB/条 → 100 万条 ≈ 2 GB；含 region 多段会更大 | 按维度推算 |

---

## 6. 速度与规模

### 6.1 流水线（它绕开"索引等待"的核心手段）

```
scan（发现文件）→ metadata（元数据 + 波形）→ semantic（生成语义向量）
```
- `js/ingest-progress.js`：`ingestUiMode()` 把 `ingest_state` 映射为 `discovered / browsable / semantic`。
- 步数按 SKU：`personal = 3 步`、`free = 2 步` → **免费档不跑 semantic**。
- UI 文案：`upload.stage.scan` / `upload.stage.metadata_waveform` / `upload.stage.semantic`。

### 6.2 可暂停 / 可续跑 / 可延后

- 状态机：`operations.db` 的 `pending_operations(kind, state, payload_json, progress_json)`，`state ∈ not_started / running / applied / failed`。
- `payload_json` 字段：`cancel_requested / user_paused / semantic_deferred / completion / completed_progress`。
- `semantic_deferred` 在 exe 出现 **13 次**；`ScanProgressTotal{ total_known, semantic_deferred }`。
- 补索引：`[index] AI backfill skips unreadable library`；UI 有 `backfill`（补全）与"停止补全"文案。
- 用户操作：`indexViewControls` 提供 暂停 / 继续 / 取消，按 operation 给不同确认（`rescan / rebuild / retry / backfill / add / merge`）。

### 6.3 并发与内存

| 项 | 值 | 证据 |
|---|---|---|
| 解码并发 | `ingest_extract=8` | `session_env` 日志 |
| 会话并发 | `ingest_sessions=4` | 同上 |
| 单会话 intra 线程 | `ingest_intra_threads=3` | 同上 |
| 解码缓存 | `DecodeCache` 预算 **1 536 MB** | 启动日志 `[cache] DecodeCache 初始化，预算 1536 MB` |
| 机器内存 | 32 492 MB | `session_env memory_mb=32492` |

### 6.4 首次建索引耗时

**没找到**任何内嵌基准（exe 里没有写死的 throughput / 条每秒常量）。
按配置推断：单条 10 s@48 k 原始波形 + stock CLAP f32 + CPU EP + intra=3，量级与「CPU 单条 165 ms」同一档；它没有靠更小的模型提速，靠的是**语义阶段延后 + 多路解码**摊平等待。

---

## 7. 三个「实现味道」

| 线索 | 结论 | 证据 |
|---|---|---|
| 预计算/缓存 | **有**：每库 `vectors.bin` + `meta.json` + `regions.emb`；SQLite 存元数据与索引位置；`.artwork` 封面缓存 | 文件名清单 |
| 边导边索 or 全量完才可用 | **边导边索**：`discovered → browsable → semantic`，语义可 `deferred` 后 `backfill`，能暂停/续跑 | `ingest-progress.js`、`pending_operations` |
| CPU 降级 / GPU 检测 | **有，但只认 NVIDIA**：`nvidia_present / runtime_installed / verified / enabled / active / verify_failed`，CUDA 组件另发；无 DirectML；`CPUExecutionProvider` 兜底 | `gpu-settings.js` + exe 字符串 |

---

## 8. 对音匣 1.0.4.5 的直接启示（三条）

1. **基线选型可以定死**：对方就是 stock CLAP 音频塔（122 MB f32、10 s@48 k、512 维、L2），没有更小的秘密武器。音匣若要 1.0.4.5 上语义检索，不需要再找"更神的模型"，需要在**工程**上做取舍（见第 2、3 条）。
2. **编码前先"区域合并"**：`region_merge_gap0.1s_no_vad` + `region_concat` 说明它把连续声音段（间隔 ≤0.1 s）合并后再编码，减少同一素材的重复编码；音匣已有的"声音段检测"可直接复用。
3. **语义必须能延后、能续跑**：`scan → metadata → semantic` 三段 + `semantic_deferred` + `pending_operations` 状态机 + 暂停/继续/取消。这决定了"导入 100 万条时用户还能不能干活"——音匣的 `index.db` 已有 TEMP `seen` 增量与 `missing` 标记，加一层 `pending_operations` 式状态机即可对齐。

> 另外：它**没有**用 ANN（HNSW/IVF/FAISS），就是 `rayon` 分片暴力内积。50 万～100 万条规模下这意味着"每次搜索扫全量"，但换来实现极简——音匣可以先暴力、后优化，不要一上来上向量库。

---

## 附录 A：证据清单

| # | 类型 | 内容 | 出处 |
|---|---|---|---|
| 1 | 字符串常量 | `"embedding_space_id": "clap-stock-630k-audioset"` 等整段 manifest | `SoundSeekerApp.exe` 内嵌 JSON |
| 2 | 字符串常量 | `crop: "loudest-10s-repeatpad"`、`preprocess: "region_merge_gap0.1s_no_vad"` | 同上 |
| 3 | 字符串常量 | `SOUNDSEEKER_SEARCH_ONNX_DIR = onnx/quantized`；`SOUNDSEEKER_SEARCH_DB = db/soundseeker.db` | exe |
| 4 | 字符串常量 | `vectors.bin` / `meta.json` / `regions.emb` / `soundseeker-index-copy.json` | exe |
| 5 | 字符串常量 | `CPUExecutionProvider` / `CUDAExecutionProvider` / "corresponding Cargo feature is not enabled" | exe |
| 6 | IPC 命令 | `search_similar` / `search_audio` / `search_audio_by_path` / `pick_audio_search_file` / `render_selection_wav_bytes` | 前端 `invoke` 调用点 |
| 7 | 前端方法 | `searchSimilar(id)` / `searchSimilarToSelection(start,end)` / `vectorRowsInScope(...)` | `table.js` / `player.js` / `search.js` |
| 8 | i18n 键值 | `sfx.ctx.find_similar`、`playback.similar.feature_name` 等 | `data/i18n/en.js` |
| 9 | 文件字节 | 音频塔 123,863,240 B；文本塔 254,294,869 B；UCS 分类器 4,710,098 B | 磁盘 `models/onnx/quantized/` |
| 10 | 日志字段 | `ingest_extract=8 / ingest_sessions=4 / ingest_intra_threads=3`、`DecodeCache 1536 MB` | `%LOCALAPPDATA%\cn.soundpic.soundseeker\logs\app.log` |
| 11 | 数据库结构 | `pending_operations(kind,state,payload_json,progress_json)`、`semantic_deferred` | `operations.db` schema |

---

## 附录 B：对照数据（音匣实测，供参考 —— 沿用骨架版记录）

| 模型 | 设备 | 单条 | 批 8 | 并行吞吐 | 100 万条 |
|---|---|---|---|---|---|
| CLAP quantized 32.7 MB | CPU | 165 ms | 142 ms | 4.85 条/秒（并行 8） | ≈ 57 小时 |
| CLAP fp32 112 MB | CPU | 203 ms | 156 ms | 3.95 条/秒（并行 4） | ≈ 70 小时 |
| CLAP fp32 112 MB | DirectML | 536 ms | 423 ms | **13.4 条/秒**（并行 16） | **≈ 21 小时** |

> 与 SoundSeeker 的对照结论：它用的是 **fp32 122–124 MB** 音频塔 + **CPU EP（NVIDIA 可选）**，配置量级与上表第二行接近；差别在"语义延后 + 8 路解码"，而不是模型更小。

---

## 附录 C：复核方式（可自己再跑一遍）

```powershell
# 1) 从 exe 还原前端（265 个文件）
node "D:\deepseek harness workspace\tools\tauri-re\tauri-assets.js" `
     "C:\Users\22846\AppData\Local\SoundSeeker\versions\1.1.8\SoundSeekerApp.exe" `
     "D:\deepseek harness workspace\_verify\ss-assets"

# 2) 前端关键词
#    audio_search / search_audio / search_similar / render_selection_wav_bytes / 以声搜声

# 3) 二进制字符串
#    embedding_space_id / repeatpad / CUDAExecutionProvider / vectors.bin / regions.emb

# 4) 磁盘实测
Get-ChildItem "C:\Users\22846\AppData\Local\SoundSeeker\versions\1.1.8\models" -Recurse -File |
  Select-Object Length, FullName
```

已还原前端源码：`D:\deepseek harness workspace\SoundSeeker\reference\raw\`（原样）、`reference\pretty\`（加缩进）。

> 本文另存一份于 `D:\deepseek harness workspace\SoundSeeker\SoundSeeker-相似音效搜索-逆向取证.md`，
> 若本文件再被覆盖，可从那里取回。
