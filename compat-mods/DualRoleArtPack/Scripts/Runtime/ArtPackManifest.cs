using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace DualRoleArtPack.Scripts.Runtime;

/// <summary>
/// <c>manifest.json</c> 的 POCO 模型（schema = 1）。
///
/// 设计取向：**按模型 id 替换**，而不是按原版资源路径替换 ——
/// 主 mod 的自定义卡 / 遗物都是"借"原版贴图（<c>PortraitPath</c> / <c>IconBaseName</c>），
/// 直接覆写原版路径会连带改掉原版同素材的道具；按模型 id 只影响我们自己的模型。
/// 唯一按路径替换的是**主 mod 自己硬拼的路径**（休息处选项 <c>res://images/ui/rest_site/option_lmc_*.png</c>）。
/// </summary>
internal sealed class ArtPackManifest
{
    /// <summary>清单版本；当前只认 1，别的值只打 WARN 但仍尽力加载。</summary>
    public int Schema { get; set; } = 1;

    /// <summary>清单里的作者备注（纯展示，不参与加载）。</summary>
    public List<string>? Readme { get; set; }

    /// <summary>自定义卡：模型 id 与卡面 / 检视大图。</summary>
    public List<ArtPackCardEntry>? Cards { get; set; }

    /// <summary>自定义遗物：模型 id 与图标 / 轮廓。</summary>
    public List<ArtPackRelicEntry>? Relics { get; set; }

    /// <summary>自定义能力（buff/状态）图标：模型 id 与小图标 / 大图标共用的一张图。</summary>
    public List<ArtPackPowerEntry>? Powers { get; set; }

    /// <summary>按完整 <c>res://</c> 路径替换的贴图（主 mod 自造路径才适合放这里）。</summary>
    public List<ArtPackPathEntry>? Paths { get; set; }
}

/// <summary>一张自定义卡的素材条目。</summary>
internal sealed class ArtPackCardEntry
{
    /// <summary>模型 id（<c>ModelId.Entry</c>，大写无关；例如 <c>local_wakuu_daddy_shield_card</c>）。</summary>
    public string? Id { get; set; }

    /// <summary>展示名（只给日志 / 裁剪工具看）。</summary>
    public string? Name { get; set; }

    /// <summary>备注（为什么借了哪张原版图之类）。</summary>
    public string? Note { get; set; }

    /// <summary>卡面 png 相对 <c>assets/</c> 的路径。</summary>
    public string? File { get; set; }

    /// <summary>卡面目标宽（按原版卡框取 250；0 = 不限制）。</summary>
    public int Width { get; set; }

    /// <summary>卡面目标高（按原版卡框取 190；0 = 不限制）。</summary>
    public int Height { get; set; }

    /// <summary>检视大图 png（可缺省；缺省时检视页沿用卡面）。</summary>
    public string? BigFile { get; set; }

    /// <summary>检视大图目标宽（原版 1000）。</summary>
    public int BigWidth { get; set; }

    /// <summary>检视大图目标高（原版 760）。</summary>
    public int BigHeight { get; set; }
}

/// <summary>一个自定义遗物的素材条目。</summary>
internal sealed class ArtPackRelicEntry
{
    /// <summary>模型 id（<c>ModelId.Entry</c>；例如 <c>local_wakuu_starter_relic</c>）。</summary>
    public string? Id { get; set; }

    /// <summary>展示名。</summary>
    public string? Name { get; set; }

    /// <summary>备注。</summary>
    public string? Note { get; set; }

    /// <summary>图标 png（小图标会等比缩到 60×60 显示，大图标取同一张）。</summary>
    public string? File { get; set; }

    /// <summary>图标目标宽（0 = 不限制）。</summary>
    public int Width { get; set; }

    /// <summary>图标目标高（0 = 不限制）。</summary>
    public int Height { get; set; }

    /// <summary>轮廓/投影 png（可缺省；缺省时复用图标本身）。</summary>
    public string? OutlineFile { get; set; }

    /// <summary>可选预留位：没放文件时只打 INFO / 保持主 mod 原状（不 WARN、不回退白图；2026-12-17 起）。</summary>
    public bool Optional { get; set; }
}

/// <summary>一个自定义能力（Power）的素材条目。</summary>
internal sealed class ArtPackPowerEntry
{
    /// <summary>模型 id（<c>ModelId.Entry</c>；例如 <c>four_elements_joy_power</c>）。</summary>
    public string? Id { get; set; }

    /// <summary>展示名。</summary>
    public string? Name { get; set; }

    /// <summary>备注。</summary>
    public string? Note { get; set; }

    /// <summary>图标 png 相对 <c>assets/</c> 的路径（同时用于小图标与大图标）。</summary>
    public string? File { get; set; }

    /// <summary>图标目标宽（原版 power_atlas 单元 64、大图标 256；本工具统一按 256 导出）。</summary>
    public int Width { get; set; }

    /// <summary>图标目标高。</summary>
    public int Height { get; set; }

    /// <summary>可选预留位：没放文件时只打 INFO / 保持主 mod 原状（不 WARN、不回退白图）。</summary>
    public bool Optional { get; set; }
}

/// <summary>按完整路径替换的贴图条目。</summary>
internal sealed class ArtPackPathEntry
{
    /// <summary>完整 <c>res://</c> 路径（必须与游戏侧请求的字符串完全一致）。</summary>
    public string? Path { get; set; }

    /// <summary>展示名。</summary>
    public string? Name { get; set; }

    /// <summary>备注。</summary>
    public string? Note { get; set; }

    /// <summary>png 相对 <c>assets/</c> 的路径。</summary>
    public string? File { get; set; }

    /// <summary>目标宽（0 = 不限制）。</summary>
    public int Width { get; set; }

    /// <summary>目标高（0 = 不限制）。</summary>
    public int Height { get; set; }

    /// <summary>可选预留位：没放文件时只打 INFO / 保持主 mod 原图（不 WARN）。</summary>
    public bool Optional { get; set; }
}
