namespace Lumen.Engine.Sessions;

public enum ReviewActionError
{
    Loading,
    Invalid,
    NotFound,
    GitHub,

    /// <summary>GitHub says the viewer may not do this (403/404).</summary>
    Forbidden,

    /// <summary>GitHub understood and refused it (422), e.g. a reviewer who isn't a collaborator.</summary>
    Rejected,
}
