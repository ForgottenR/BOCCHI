using BOCCHI.Common.Data.Aethernet;

namespace BOCCHI.Automator.Services.Paths;

public interface IReturnReadiness
{
    bool CanCastSoon();
}

public sealed class OccultReturnReadiness : IReturnReadiness
{
    public bool CanCastSoon() => OccultReturn.CanCastSoon();
}
