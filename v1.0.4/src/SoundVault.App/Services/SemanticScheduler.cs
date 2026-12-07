using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;

namespace SoundVault.App.Services;

/// <summary>语义索引的运行状态（持久化到 emb_meta，重启后接着用）。</summary>
public enum SemanticState
{
    /// <summary>先欠着：没有任何东西在跑，用户没同意就不跑（升级后的默认状态）。</summary>
    Deferred,

    Running,
    Paused,
    Done
}

/// <summary>索引强度（用户可选）。</summary>
public enum SemanticSpeed
{
    /// <summary>节能：CPU 闲着才跑，1 条/秒量级。</summary>
    Eco,

    Normal,

    /// <summary>快：不限空闲，用满配额（仍让路给播放/操作）。</summary>
    Fast
}

/// <summary>
/// 语义索引调度器（M3）。设计目标只有一个：**永远不阻塞用户**。
///
/// 借鉴 SoundSeeker 1.1.8 的做法（见 v1.0.4/SoundSeeker-相似音效搜索-逆向取证.md）：
///  - 语义是"最后一段"，可以先欠着（deferred），用户同意才跑；
///  - 状态机 + 进度持久化，能暂停/续跑/断电重来；
///  - 资源用配额（会话数、速率、优先级），不是"有多少核开多少核"。
///
/// 闸门（任一不满足就等）：
///  1. 进程/线程优先级 = BelowNormal；
///  2. 正在播放音频 → 停；
///  3. 用户最近 900 ms 有操作 → 停；
///  4. 电池 < 30% 且没插电 → 停；
///  5. Eco/Normal 模式要求 CPU 占用 < 40% 才干活。
/// </summary>
public sealed class SemanticScheduler : IDisposable
{
    private readonly IndexDb _db;
    private readonly SemanticIndex _index;
    private readonly Func<bool> _isPlaying;
    private readonly Func<long> _idleMs;

    private Task? _loop;
    private CancellationTokenSource? _cts;
    private readonly object _gate = new();

    private PerformanceCounter? _cpu;

    public ClapEmbedder? Embedder { get; private set; }
    public string ModelId { get; private set; } = "";
    public int Ver { get; private set; } = 1;

    public SemanticState State { get; private set; } = SemanticState.Deferred;
    public SemanticSpeed Speed { get; set; } = SemanticSpeed.Eco;

    public int DoneCount { get; private set; }

    /// <summary>缺向量的总数（含尚未排队的）。</summary>
    public int PendingCount { get; private set; }

    /// <summary>队列里真正排着的条数。</summary>
    public int QueueCount { get; private set; }
    public string LastMessage { get; private set; } = "";

    /// <summary>状态或进度变化（UI 用，可能来自后台线程）。</summary>
    public event Action? Changed;

    public SemanticScheduler(IndexDb db, Func<bool> isPlaying, Func<long> idleMs)
    {
        _db = db;
        _index = new SemanticIndex(db);
        _isPlaying = isPlaying;
        _idleMs = idleMs;
    }

    // ── 生命周期 ──────────────────────────────────────────

    public void LoadState(string model, int ver)
    {
        ModelId = model;
        Ver = ver;

        var s = _db.EmbMetaGet("semantic_state");

        State = s switch
        {
            "running" => SemanticState.Paused,     // 上次没跑完就退出了 → 这次当"暂停"，等用户或闸门放行
            "paused" => SemanticState.Paused,
            "done" => SemanticState.Done,
            _ => SemanticState.Deferred
        };

        DoneCount = _index.VectorCount(model, ver);
        PendingCount = _db.EmbMissingCount();      // 缺向量的总数（含没排队的），界面才好说"待建立 N"
        Raise();
    }

    public void SetState(SemanticState s, string why = "")
    {
        State = s;

        if (why.Length > 0) LastMessage = why;

        _db.EmbMetaSet("semantic_state", s.ToString().ToLowerInvariant());
        Raise();
    }

    /// <summary>把"库里有、但还没向量"的文件排进队列（全量后台模式用）。</summary>
    public int EnqueueMissing(int prio = 9)
    {
        var paths = _db.EmbMissingAll();
        return paths.Count == 0 ? 0 : _index.Enqueue(paths, prio);
    }

    public int Enqueue(IEnumerable<string> paths, int prio = 0)
    {
        int added = _index.Enqueue(paths, prio);

        QueueCount = _index.PendingCount();
        PendingCount = _db.EmbMissingCount();
        Raise();

        // 循环已经退出（Deferred/Done）时再排队，要把它重新叫醒，否则新导入永远不建
        if (added > 0 && State is SemanticState.Deferred or SemanticState.Done) Start();

        return added;
    }

    public void Start()
    {
        if (_loop is { IsCompleted: false }) return;

        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        try
        {
            // 整个进程降优先级：索引再急也不该抢前台
            Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch { }

        _loop = Task.Run(() => LoopAsync(token), token);
    }

    public void Pause(string why = "已暂停")
    {
        if (State == SemanticState.Running) SetState(SemanticState.Paused, why);
        _cts?.Cancel();
    }

    public void Dispose()
    {
        _cts?.Cancel();
        Embedder?.Dispose();
        Embedder = null;
        _cpu?.Dispose();
        _cpu = null;
    }

    // ── 主循环 ────────────────────────────────────────────

    private async Task LoopAsync(CancellationToken ct)
    {
        if (Embedder is null && !TryLoadModel(out var err))
        {
            SetState(SemanticState.Paused, err);
            return;
        }

        SetState(SemanticState.Running, "正在建立语义索引");
        var rate = new RateGate(TargetPerMinute());

        while (!ct.IsCancellationRequested)
        {
            QueueCount = _index.PendingCount();
            DoneCount = _index.VectorCount(ModelId, Ver);
            PendingCount = _db.EmbMissingCount();
            Raise();

            if (PendingCount == 0)
            {
                SetState(SemanticState.Done, "语义索引已完成");
                return;
            }

            if (QueueCount == 0)
            {
                // 还缺向量，但队列是空的（用户选了"仅新导入"或还没同意）→ 先欠着，别空转
                SetState(SemanticState.Deferred, "等用户决定是否建立历史库索引");
                return;
            }

            var (ok, why) = Gate();

            if (!ok)
            {
                LastMessage = why;
                Raise();
                await Task.Delay(1500, ct).ContinueWith(_ => { });
                continue;
            }

            var batch = _index.TakeBatch(Speed == SemanticSpeed.Fast ? 8 : 4);

            if (batch.Count == 0)
            {
                await Task.Delay(800, ct).ContinueWith(_ => { });
                continue;
            }

            var monos = new List<float[]>();
            var rates = new List<int>();
            var keep = new List<string>();

            foreach (var p in batch)
            {
                if (ct.IsCancellationRequested) break;

                if (!TryDecode(p, out var mono, out var sr))
                {
                    _index.MarkFailed(p);     // 坏文件出队，别卡队头
                    continue;
                }

                monos.Add(mono);
                rates.Add(sr);
                keep.Add(p);
            }

            if (monos.Count == 0) continue;

            var vectors = Embedder!.EmbedBatch(monos, rates[0]);

            // 区域向量（v1.0.4.5）：一条素材里如果有多段"分开的声音"，
            // 各段单独编码，检索时取最像的那段（长环境音里只有一小段是目标时差别很大）
            var regionOwners = new List<(string Path, int Count)>();
            var regionMonos = new List<float[]>();

            for (int i = 0; i < keep.Count && i < monos.Count; i++)
            {
                var regions = SplitRegions(monos[i], rates[i]);
                regionOwners.Add((keep[i], regions.Count));
                regionMonos.AddRange(regions);
            }

            List<float[]?> regionVectors = new();

            if (regionMonos.Count > 0)
                regionVectors = Embedder.EmbedBatch(regionMonos, rates[0]);

            int rv = 0;

            for (int i = 0; i < keep.Count && i < vectors.Count; i++)
            {
                var v = vectors[i];

                if (v is null)
                {
                    _index.MarkFailed(keep[i]);
                    continue;
                }

                _index.SaveVector(keep[i], ModelId, Ver, v);

                // 把本轮这条素材的区域向量写进去
                if (i < regionOwners.Count)
                {
                    var (path, count) = regionOwners[i];
                    var mine = new List<float[]>();

                    for (int k = 0; k < count && rv < regionVectors.Count; k++, rv++)
                        if (regionVectors[rv] is { } rvec) mine.Add(rvec);

                    if (mine.Count > 0)
                    {
                        _index.DropRegions(path);
                        _index.SaveRegions(path, ModelId, Ver, mine);
                    }
                }
            }

            DoneCount = _index.VectorCount(ModelId, Ver);
            PendingCount = _index.PendingCount();
            LastMessage = $"已建 {DoneCount:N0} 条，剩余 {PendingCount:N0} 条";
            Raise();

            await rate.WaitAsync(keep.Count, ct);
        }
    }

    private int TargetPerMinute() => Speed switch
    {
        SemanticSpeed.Fast => 600,
        SemanticSpeed.Normal => 300,
        _ => 90
    };

    /// <summary>
    /// 把一条素材切成"声音段"（20 ms 帧、间隔 ≤0.1 s 合并），最多取 3 段最长的。
    /// 只有一段（或都太短）时返回空 —— 那种情况整条向量已经够用，别白算。
    /// </summary>
    private static List<float[]> SplitRegions(float[] mono, int rate)
    {
        var result = new List<float[]>();
        if (mono.Length == 0 || rate <= 0) return result;

        int frame = Math.Max(1, rate / 50);                 // 20 ms
        int gap = (int)(rate * 0.1);                        // 合并间隔 0.1 s
        int minLen = (int)(rate * 0.15);                    // 太短不算一段

        var frames = mono.Length / frame;
        if (frames < 4) return result;

        var rms = new double[frames];
        double peak = 0;

        for (int f = 0; f < frames; f++)
        {
            double sum = 0;
            int off = f * frame;

            for (int i = 0; i < frame; i++) sum += (double)mono[off + i] * mono[off + i];

            rms[f] = Math.Sqrt(sum / frame);
            if (rms[f] > peak) peak = rms[f];
        }

        if (peak <= 1e-5) return result;

        double gate = peak * 0.12;

        // 标记有声帧 → 合并成段（允许 gap 内的静音）
        var segs = new List<(int Start, int End)>();
        int s = -1, silence = 0;

        for (int f = 0; f < frames; f++)
        {
            bool loud = rms[f] >= gate;

            if (loud)
            {
                if (s < 0) s = f;
                silence = 0;
            }
            else if (s >= 0)
            {
                silence++;

                if (silence * frame >= gap)
                {
                    segs.Add((s, f - silence + 1));
                    s = -1;
                    silence = 0;
                }
            }
        }

        if (s >= 0) segs.Add((s, frames));

        // 只保留够长的
        segs = segs.Where(x => (x.End - x.Start) * frame >= minLen).ToList();

        if (segs.Count < 2) return result;                  // 只有一段 = 整条，无需区域向量

        foreach (var (a, b) in segs.OrderByDescending(x => x.End - x.Start).Take(3))
        {
            int from = a * frame;
            int len = Math.Min((b - a) * frame, mono.Length - from);
            var slice = new float[len];
            Array.Copy(mono, from, slice, 0, len);
            result.Add(slice);
        }

        return result;
    }

    /// <summary>闸门判断：返回 false 表示现在不该干活。</summary>
    private (bool Ok, string Why) Gate()
    {
        try
        {
            // 自测开关：SV_SEMANTIC_IGNORE_INPUT=1 时跳过"播放 / 操作"两道闸
            // （只在跑吞吐测试时用；正常使用保持让路，界面才不会被抢）
            if (Environment.GetEnvironmentVariable("SV_SEMANTIC_IGNORE_INPUT") != "1")
            {
                if (_isPlaying()) return (false, "正在播放，先让路");

                if (_idleMs() < 900) return (false, "你在操作，先让路");
            }

            var power = System.Windows.Forms.SystemInformation.PowerStatus;

            if (power.BatteryChargeStatus != System.Windows.Forms.BatteryChargeStatus.NoSystemBattery
                && power.PowerLineStatus != System.Windows.Forms.PowerLineStatus.Online
                && power.BatteryLifePercent is > 0 and < 0.30f)
                return (false, "电池电量偏低，暂缓");

            if (Speed != SemanticSpeed.Fast && CpuBusy()) return (false, "机器在忙，等一下");
        }
        catch
        {
            // 闸门自己出错就别挡路
        }

        return (true, "");
    }

    private bool CpuBusy()
    {
        try
        {
            _cpu ??= new PerformanceCounter("Processor", "% Processor Time", "_Total");
            _cpu.NextValue();                       // 第一次总是 0，吃掉
            Thread.Sleep(60);
            return _cpu.NextValue() > 40f;
        }
        catch
        {
            return false;
        }
    }

    private bool TryLoadModel(out string error)
    {
        error = "";

        try
        {
            // 模型查找顺序：随包(exe 同级 models\) → 数据目录 → 环境变量（开发期）
            var candidates = new[]
            {
                System.IO.Path.Combine(AppContext.BaseDirectory, "models", "clap_audio_model.onnx"),
                System.IO.Path.Combine(AppPaths.DataDir, "models", "clap_audio_model.onnx"),
                Environment.GetEnvironmentVariable("SV_CLAP_MODEL") ?? ""
            };

            var path = candidates.FirstOrDefault(p => p.Length > 0 && System.IO.File.Exists(p)) ?? candidates[1];

            if (!System.IO.File.Exists(path))
            {
                error = "还没装语义模型（" + path + "）";
                return false;
            }

            Embedder = new Services.ClapEmbedder(path, useGpu: false);
            return true;
        }
        catch (Exception ex)
        {
            error = "模型加载失败：" + ex.Message;
            return false;
        }
    }

    private static bool TryDecode(string path, out float[] mono, out int rate)
    {
        mono = Array.Empty<float>();
        rate = 48000;

        lock (Audio.AudioClip.DecodeGate)
        try
        {
            using var reader = Audio.AudioClip.OpenReader(path, background: true);
            if (reader is null) return false;

            var sp = reader.ToSampleProvider();
            int ch = Math.Max(1, sp.WaveFormat.Channels);
            rate = sp.WaveFormat.SampleRate;
            int frames = (int)Math.Min(rate * 10.0, reader.Length / Math.Max(1, reader.WaveFormat.BlockAlign));

            if (frames <= 0) return false;

            var buf = new float[frames * ch];
            int read = sp.Read(buf, 0, buf.Length);

            mono = new float[read / ch];

            for (int i = 0; i < mono.Length; i++)
            {
                float s = 0;
                for (int c = 0; c < ch; c++) s += buf[i * ch + c];
                mono[i] = s / ch;
            }

            return mono.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private void Raise()
    {
        try { Changed?.Invoke(); } catch { }
    }

    /// <summary>简单的速率闸：不超过每分钟 N 条。</summary>
    private sealed class RateGate
    {
        private readonly int _perMinute;
        private readonly Stopwatch _sw = Stopwatch.StartNew();
        private long _done;

        public RateGate(int perMinute) => _perMinute = Math.Max(10, perMinute);

        public async Task WaitAsync(int count, CancellationToken ct)
        {
            _done += count;

            double allowedMs = _done * 60000.0 / _perMinute;
            double wait = allowedMs - _sw.Elapsed.TotalMilliseconds;

            if (wait > 5) await Task.Delay((int)Math.Min(wait, 5000), ct).ContinueWith(_ => { });
        }
    }
}
