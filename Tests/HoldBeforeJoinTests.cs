using Th3Essentials.Sombreterre;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace Tests;

public class HoldBeforeJoinTests
{
    /// <summary>The three game methods the hold patches exist in this build of the server.</summary>
    [Fact]
    public void Every_patched_method_exists()
    {
        try
        {
            HoldBeforeJoin.Apply(new NullLogger());
            Assert.Equal(3, HoldBeforeJoin.PatchedMethods);
        }
        finally
        {
            HoldBeforeJoin.Remove();
        }
    }

    [Theory]
    [InlineData(EnumClientState.Connecting, true)]
    [InlineData(EnumClientState.Queued, true)]
    [InlineData(EnumClientState.Admitted, true)]
    [InlineData(EnumClientState.Connected, false)]
    [InlineData(EnumClientState.Playing, false)]
    [InlineData(EnumClientState.Offline, false)]
    public void Held_from_identification_until_the_client_has_loaded(EnumClientState state, bool held)
    {
        Assert.Equal(held, HoldBeforeJoin.Pending(state));
    }

    private sealed class NullLogger : LoggerBase
    {
        protected override void LogImpl(EnumLogType logType, string format, params object[] args)
        {
        }
    }
}
