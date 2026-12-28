namespace MappingTheRealm.Ipc;

public sealed record MovementOptions
{
    public bool? ReplaceOwnRoute { get; init; }
    public bool? QueueIfBusy { get; init; }
    public bool? EnterHouse { get; init; }
    public bool? StayInZone { get; init; }
    public string? Profile { get; init; }
    public bool? PreferCheapest { get; init; }
    public bool? PreferFastest { get; init; }
    public int? MinimumPaidTravelSavingsSeconds { get; init; }
    public bool? UseMount { get; init; }
    public bool? UseMountRoulette { get; init; }
    public uint? MountId { get; init; }
    public bool? LandAndDismount { get; init; }
    public bool? UseFlight { get; init; }
    public bool? UseJumps { get; init; }
    public bool? UseSprint { get; init; }
    public uint? MinMountDistance { get; init; }
    public uint? MinRunDistance { get; init; }
    public bool? UseAetherytes { get; init; }
    public bool? UseAethernet { get; init; }
    public bool? UseWarps { get; init; }
    public bool? UseChocoboPorter { get; init; }
    public bool? UseConnectionCheck { get; init; }
    public int? MinimumGilReserve { get; init; }
    public uint[]? ExcludedAetheryteIds { get; init; }
}
