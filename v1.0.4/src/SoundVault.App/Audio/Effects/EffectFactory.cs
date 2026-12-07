using System;
using System.Collections.Generic;
using SoundVault.App.Services;

namespace SoundVault.App.Audio.Effects;

/// <summary>效果块注册表：Id → 实例。新增效果只要在这里加一行。</summary>
public static class EffectFactory
{
    private static readonly Dictionary<string, Func<IEffect>> Registry = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pitch"]   = () => new LegacyEffects.PitchEffect(),
        ["speed"]   = () => new LegacyEffects.SpeedEffect(),
        ["filter"]  = () => new LegacyEffects.FilterEffect(),
        ["mono"]    = () => new LegacyEffects.MonoEffect(),
        ["reverse"] = () => new LegacyEffects.ReverseEffect(),
        ["eq"]      = () => new EqEffect(),
        ["comp"]    = () => new CompEffect(),
        ["drive"]   = () => new DriveEffect(),
        ["limiter"] = () => new LimiterEffect(),
        ["space"]   = () => new SpaceEffect()
    };

    /// <summary>界面上「＋ 添加块…」能选的清单（按这个顺序显示）。</summary>
    public static readonly string[] Order =
    {
        "eq", "comp", "drive", "space", "limiter", "pitch", "speed", "filter", "mono", "reverse"
    };

    public static IEffect? Create(string id)
        => Registry.TryGetValue(id, out var f) ? f() : null;

    public static string DisplayNameOf(string id)
        => Create(id)?.DisplayName ?? id;

    public static IEnumerable<string> KnownIds => Registry.Keys;

    /// <summary>把老版本固定的 ProcessChain 转成一条导出链（兼容迁移用）。</summary>
    public static EffectChain FromLegacy(ProcessChain legacy)
    {
        var chain = new EffectChain { Name = "旧参数" };

        if (Math.Abs(legacy.PitchSemitones) > 0.001)
        {
            var p = (LegacyEffects.PitchEffect)Create("pitch")!;
            p.Semitones = legacy.PitchSemitones;
            chain.Items.Add(p);
        }

        if (Math.Abs(legacy.Speed - 1) > 0.001)
        {
            var s = (LegacyEffects.SpeedEffect)Create("speed")!;
            s.Speed = legacy.Speed;
            chain.Items.Add(s);
        }

        if (legacy.HighPassHz > 0 || legacy.LowPassHz > 0)
        {
            var f = (LegacyEffects.FilterEffect)Create("filter")!;
            f.HighPassHz = legacy.HighPassHz;
            f.LowPassHz = legacy.LowPassHz;
            chain.Items.Add(f);
        }

        if (legacy.Mono)
        {
            var m = (LegacyEffects.MonoEffect)Create("mono")!;
            m.Mode = 0;
            chain.Items.Add(m);
        }

        if (legacy.Reverse)
            chain.Items.Add(Create("reverse")!);

        return chain;
    }
}
