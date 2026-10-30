namespace Alpheon.Domain;

public static class InstrumentCatalogVisibilityPolicy
{
    public static bool Include(InstrumentStatus status, bool includeUnavailable) =>
        status == InstrumentStatus.Active || includeUnavailable;

    public static bool CanSelect(InstrumentStatus status) => status == InstrumentStatus.Active;
}
