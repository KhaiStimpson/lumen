namespace Lumen.Domain;

public enum CheckState
{
    Pending,
    Success,
    Failure,
    Neutral,
    Skipped,
    Cancelled,
}
