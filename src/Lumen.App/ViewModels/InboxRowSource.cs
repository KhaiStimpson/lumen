namespace Lumen.App.ViewModels;

/// <summary>Where a row came from: the inbox section it sits in, or the local branches list.</summary>
public enum InboxRowSource
{
    Requested,
    Mine,
    Watched,
    Local,
}
