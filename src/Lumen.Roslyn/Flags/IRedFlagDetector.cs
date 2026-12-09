using Lumen.Domain;

namespace Lumen.Roslyn.Flags;

/// <summary>One row of the red-flag table. Says only what it found.</summary>
public interface IRedFlagDetector
{
    IEnumerable<RedFlag> Detect(FlagFile file, FlagContext context);
}
