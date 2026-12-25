using SuperNewRoles.Modules;
using Xunit;

namespace SuperNewRoles.Tests;

public class HarmonyCoroutinePatchTests
{
    private class Routines
    {
        public class _CoConnect_d__1 { }
        public class _CoConnectToGameServer_d__2 { public int mode => 0; }
        public class _CoConnect_d__3 { public int mode => 0; }
        public class _InitializeStore_d__125 { }
    }

    private class MissingOverload
    {
        public class _CoConnect_d__1 { }
        public class _CoConnectToGameServer_d__2 { public int mode => 0; }
    }

    [Fact]
    public void SelectsOnlyTheExactOverloadWithMode()
    {
        Assert.Equal(typeof(Routines._CoConnect_d__3),
            HarmonyCoroutinePatchProcessor.FindCoroutineType(typeof(Routines), "CoConnect", "mode"));
        Assert.Null(HarmonyCoroutinePatchProcessor.FindCoroutineType(typeof(MissingOverload), "CoConnect", "mode"));
    }

    [Fact]
    public void StoreLookupDoesNotRequireASpecificNumber()
    {
        Assert.Equal(typeof(Routines._InitializeStore_d__125),
            HarmonyCoroutinePatchProcessor.FindCoroutineType(typeof(Routines), "InitializeStore"));
    }
}
