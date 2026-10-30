using Alpheon.Domain;

namespace Alpheon.Application;

public sealed class PlanFeatureRequiredException(PlanFeature feature)
    : UnauthorizedAccessException("Bu özellik mevcut abonelik planınıza dahil değildir.")
{
    public PlanFeature Feature { get; } = feature;
}
