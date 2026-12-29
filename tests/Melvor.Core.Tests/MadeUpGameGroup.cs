using Xunit;

namespace Melvor.Core.Tests;

/// <summary>
/// Tests that search gear and plan on a made-up game keep every core busy, so they run by themselves: beside them a test that waits a few seconds for a
/// background job can run out of time on a small machine.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public class MadeUpGameGroup
{
    public const string Name = "Made-up game";
}
