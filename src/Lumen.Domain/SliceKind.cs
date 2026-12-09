using System.Text.Json.Serialization;

namespace Lumen.Domain;

/// <summary>What a slice is.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SliceKind>))]
public enum SliceKind
{
    /// <summary>The code behind one entry point.</summary>
    Feature,

    /// <summary>Code two or more slices use, reviewed once: one slice per group of shared files that belong together.</summary>
    Shared,

    /// <summary>Changed code no seed reaches, used by unchanged code.</summary>
    UnlinkedUsed,

    /// <summary>Changed code nothing uses.</summary>
    UnlinkedUnused,

    /// <summary>Files whose every change folds as proven mechanical.</summary>
    MechanicalOnly,

    /// <summary>Every file the change deletes, confirmed in one place.</summary>
    Deleted,

    /// <summary>Changed code that belongs together with no changed entry point above it, named after the file at its top.</summary>
    Group,

    /// <summary>Files that are not code the slicer links: docs, build and config, infrastructure, styles, site-wide files, loose tests.</summary>
    Supporting,
}
