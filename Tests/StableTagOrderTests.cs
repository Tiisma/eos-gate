using Th3Essentials.Sombreterre;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.Common.Datastructures;

namespace Tests;

public class StableTagOrderTests
{
    private static readonly ILogger Logger = new NullLogger();

    /// <summary>Both registry types of this build expose the internal map the order is read from.</summary>
    [Fact]
    public void Reads_both_registries_in_number_order()
    {
        var entities = new ConcurrentTagRegistryFast(Logger, "test entities");
        var collectibles = new ConcurrentTagRegistry(Logger, "test collectibles");
        ((ITagRegistry<TagSetFast>)entities).Register("swarm", "villager", "ferocious");
        ((ITagRegistry<TagSet>)collectibles).Register("weapon", "flux");

        Assert.Equal(new[] { "swarm", "villager", "ferocious" }, StableTagOrder.NamesInOrder(entities));
        Assert.Equal(new[] { "weapon", "flux" }, StableTagOrder.NamesInOrder(collectibles));
    }

    /// <summary>Tags registered after the saved ones, in whatever order, come after them.</summary>
    [Fact]
    public void Saved_tags_keep_their_numbers_and_new_ones_follow()
    {
        var registry = new ConcurrentTagRegistryFast(Logger, "test entities");
        int known = StableTagOrder.PreRegister(registry, new[] { "villager", "swarm", "ferocious" }, Logger);
        ((ITagRegistry<TagSetFast>)registry).Register("habitat-air", "ferocious", "swarm");

        Assert.Equal(3, known);
        Assert.Equal(new[] { "villager", "swarm", "ferocious", "habitat-air" }, StableTagOrder.NamesInOrder(registry));
    }

    [Fact]
    public void Order_file_round_trips()
    {
        string path = Path.Combine(Path.GetTempPath(), $"tag-order-{Guid.NewGuid():N}.json");
        try
        {
            Assert.Null(StableTagOrder.Read(path, Logger));
            StableTagOrder.Write(path, new TagOrder { Entities = new[] { "swarm", "villager" }, Collectibles = new[] { "flux" } });
            var read = StableTagOrder.Read(path, Logger);
            Assert.NotNull(read);
            Assert.Equal(new[] { "swarm", "villager" }, read!.Entities);
            Assert.Equal(new[] { "flux" }, read.Collectibles);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class NullLogger : LoggerBase
    {
        protected override void LogImpl(EnumLogType logType, string format, params object[] args)
        {
        }
    }
}
