namespace Lumen.App.Motion;

/// <summary>The Gauge motion roles (gauge-design-kit COMPONENTS.md, Motion), with the kit's timings.</summary>
public enum MotionPreset
{
    /// <summary>Hover, pressed, selected, toggled: colour only, motion-fast.</summary>
    State,

    /// <summary>Menus, popovers, toasts: motion-fast, ease-enter.</summary>
    Reveal,

    /// <summary>Sheets and the docked inspector: motion-base in.</summary>
    Panel,

    /// <summary>Moving between peers or levels: motion-base, a motion-shift slide plus a fade.</summary>
    Navigate,

    /// <summary>Rows added, removed or reordered: motion-base; a list fades in as a whole.</summary>
    Layout,

    /// <summary>A value easing to its new place over motion-base; indeterminate progress loops every indeterminate-cycle.</summary>
    Progress,

    /// <summary>Drag and pinch follow the pointer, then settle over motion-slow.</summary>
    Direct,
}
