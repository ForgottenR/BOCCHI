using BOCCHI.Common.Config.Renderers;
using BOCCHI.Common.Services;
using Ocelot.Services.Translation;
using Xunit;

namespace BOCCHI.Tests;

public class PathfindingDependencyTests
{
    [Fact]
    public void PathfindingCatalogUsesMiroddingRealmAndOffersNoVnavInstallTarget()
    {
        Assert.Null(typeof(DependencyPlugins).GetField("VNavmesh"));
        Assert.Equal("MappingTheRealm", DependencyPlugins.MappingTheRealm.InternalName);
        Assert.True(DependencyPlugins.MappingTheRealm.CanInstall);
        Assert.Equal("https://love.puni.sh/ment.json", DependencyPlugins.MappingTheRealm.PrimaryRepositoryUrl);
        Assert.Contains("vnavmesh", DependencyPlugins.PathfindingStatusLabel);
        Assert.Contains("MappingTheRealm", DependencyPlugins.PathfindingStatusLabel);
    }

    [Theory]
    [InlineData(false, false, "not_working", false, false)]
    [InlineData(false, true, "not_working", false, false)]
    [InlineData(true, false, "map_loading", true, true)]
    [InlineData(true, true, "ready", true, false)]
    public void PathfindingStatusComesFromIpcAlone(bool ipcAvailable, bool meshReady, string labelSuffix, bool ok, bool pending)
    {
        ITranslator translator = StandIn.For<ITranslator>(t => t.Answers("T", args => args[0] as string));

        var (label, isOk, isPending) = PluginDependencyStatusRenderer.ResolveIpcOnlyStatus(ipcAvailable, meshReady, translator);

        Assert.EndsWith(labelSuffix, label);
        Assert.Equal(ok, isOk);
        Assert.Equal(pending, isPending);
    }
}
