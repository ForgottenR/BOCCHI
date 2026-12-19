using BOCCHI.Common.Data.Paths;
using Ocelot.Chain;
using Ocelot.Ipc.MappingTheRealm;

namespace BOCCHI.Common.Services.Paths;

public interface IPathStepExecutor
{
    Task<ChainResult> Execute(IPathStep step, MovementOptions? options = null);
}
