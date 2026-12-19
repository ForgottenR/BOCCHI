using BOCCHI.Common.Data.Paths;
using Ocelot.Ipc.MappingTheRealm;
using System.Numerics;

namespace BOCCHI.Common.Services.Paths;

public interface IZoneNavigator : IMappingTheRealmIpc
{
    Task<List<PathStep>> Plan(Vector3 from, Vector3 destination, bool allowReturn, bool allowAethernet = true, CancellationToken token = default);
}
