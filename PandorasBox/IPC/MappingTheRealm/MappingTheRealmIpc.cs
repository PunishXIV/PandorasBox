using System;
using System.Numerics;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;

using MeshStatus = (uint TerritoryId, bool GroundReady, bool FlightReady, bool JumpsReady, bool IsBuilding, float Progress);
using Address = (int Id, string Name, uint TerritoryId, System.Numerics.Vector3 Position, int? Ward);
using Unlock = (byte Kind, uint DataId, uint UnlockId, System.Numerics.Vector3 Position, bool Unlocked, bool Available);
using MovementPolicy = (bool UseMount, bool UseMountRoulette, uint MountId, bool UseFlight, bool UseSprint, uint MinMountDistance, uint MinRunDistance);
using Mender = (uint BaseId, string Name, uint TerritoryId, System.Numerics.Vector3 Position);
using PartialPathResult = (bool ReachedDestination, uint TerritoryId, System.Numerics.Vector3 Position);
using WalkableGrid = (System.Numerics.Vector2 Origin, int Size, float[] Heights);

namespace MappingTheRealm.Ipc;

public sealed class MappingTheRealmIpc
{
    private readonly ICallGateSubscriber<bool> isReady;
    private readonly ICallGateSubscriber<bool> isPathingForCaller;
    private readonly ICallGateSubscriber<bool> isMoving;
    private readonly ICallGateSubscriber<bool> isPathfinding;
    private readonly ICallGateSubscriber<MeshStatus> getMeshStatus;
    private readonly ICallGateSubscriber<bool> getJumpsEnabled;
    private readonly ICallGateSubscriber<uint, Task<bool>> buildZone;
    private readonly ICallGateSubscriber<Task> buildJumps;
    private readonly ICallGateSubscriber<string> getNavigationStatus;
    private readonly ICallGateSubscriber<bool> canFly;
    private readonly ICallGateSubscriber<Vector3, bool?> isLandable;
    private readonly ICallGateSubscriber<Vector3?> getMapFlagPosition;
    private readonly ICallGateSubscriber<Vector3, float, float, Vector3?> getNearestPointOnMesh;
    private readonly ICallGateSubscriber<Vector3, bool, float, Vector3?> getFloor;
    private readonly ICallGateSubscriber<Vector3, float, float, CancellationToken, Task<WalkableGrid?>> getWalkableGrid;
    private readonly ICallGateSubscriber<uint, Vector2, Vector2, object> groundChanged;
    private readonly ICallGateSubscriber<Vector3, Vector3, bool, CancellationToken, Task<Vector3[]>> calculatePath;
    private readonly ICallGateSubscriber<Vector3, Vector3, bool, CancellationToken, Task<float?>> getPathDistance;
    private readonly ICallGateSubscriber<Vector3, bool, Task> moveTo;
    private readonly ICallGateSubscriber<Vector3[], bool, Task> moveAlongPath;
    private readonly ICallGateSubscriber<Address[]> getAddresses;
    private readonly ICallGateSubscriber<uint, Unlock[]> getUnlocks;
    private readonly ICallGateSubscriber<int, Task> pathToAddress;
    private readonly ICallGateSubscriber<Task> pathToMapFlag;
    private readonly ICallGateSubscriber<uint[], MovementOptions?, Task> pathToNearestEnpc;
    private readonly ICallGateSubscriber<uint[], MovementOptions?, Task> pathToNearestInteractable;
    private readonly ICallGateSubscriber<Task<int>> buildFishingSpots;
    private readonly ICallGateSubscriber<uint, uint[]> getFishingWaterBodies;
    private readonly ICallGateSubscriber<uint, uint, Task> travelToFishingWaterBody;
    private readonly ICallGateSubscriber<int> version;
    private readonly ICallGateSubscriber<uint, Vector3, CancellationToken, Task<string>> simulate;
    private readonly ICallGateSubscriber<string[]> profiles;
    private readonly ICallGateSubscriber<uint,Task<Dictionary<uint,string>>> landmarks;
    private readonly ICallGateSubscriber<uint,uint,Task<(Vector3 Center,Vector3 Size,float Yaw,bool Cylinder)[]>> landmarkAreas;
    private readonly ICallGateSubscriber<uint,Vector3,Task<uint[]>> landmarkIds;
    private readonly ICallGateSubscriber<uint,uint,Task> travelLandmark;
    private readonly ICallGateSubscriber<uint,Vector2[],float,byte,float,Task<string>> addArea;
    private readonly ICallGateSubscriber<string,Task<bool>> removeArea;
    private readonly ICallGateSubscriber<bool> isPathing;
    private readonly ICallGateSubscriber<uint, MovementOptions?, Task> pathToTerritory;
    private readonly ICallGateSubscriber<uint, Vector3, MovementOptions?, Task> pathTo;
    private readonly ICallGateSubscriber<uint, Vector3, MovementOptions?, Task<PartialPathResult>> pathToAllowPartial;
    private readonly ICallGateSubscriber<uint, Vector3, float, bool, MovementOptions?, Task> pathToArea;
    private readonly ICallGateSubscriber<MovementPolicy> getMovementPolicy;
    private readonly ICallGateSubscriber<uint, Vector3, int, MovementOptions?, Task> pathToHousing;
    private readonly ICallGateSubscriber<uint, int, int, MovementOptions?, Task> pathToHousingPlot;
    private readonly ICallGateSubscriber<uint, Vector3, uint, float, MovementOptions?, Task> pathToInteractable;
    private readonly ICallGateSubscriber<uint, uint, float, MovementOptions?, Task> pathToInteractableById;
    private readonly ICallGateSubscriber<uint, Vector3, uint[], MovementOptions?, Task> pathToAnyInteractable;
    private readonly ICallGateSubscriber<uint, Vector3, uint, int, MovementOptions?, Task> pathToHousingInteractable;
    private readonly ICallGateSubscriber<uint, MovementOptions?, Task> pathToEnpc;
    private readonly ICallGateSubscriber<CancellationToken, Task<Mender[]>> getMenders;
    private readonly ICallGateSubscriber<MovementOptions?, Task> pathToNearestMender;
    private readonly ICallGateSubscriber<uint, Task> visitWorld;
    private readonly ICallGateSubscriber<uint, Task<byte[]>> missingRegions;
    private readonly ICallGateSubscriber<uint, byte, Task> exploreRegion;
    private readonly ICallGateSubscriber<uint, Vector3, CancellationToken, MovementOptions?, Task<bool>> canReach;
    private readonly ICallGateSubscriber<uint[], MovementOptions?, Task> pathToNearestEobj;
    private readonly ICallGateSubscriber<(uint TerritoryId, Vector3 Position)[], CancellationToken, Task<int>> findClosestDestination;
    private readonly ICallGateSubscriber<uint, float, float, Task> followNpc;
    private readonly ICallGateSubscriber<uint, int, bool, int, MovementOptions?, Task> apartment;
    private readonly ICallGateSubscriber<MovementOptions?, Task> vesper;
    private readonly ICallGateSubscriber<Vector3, bool, MovementOptions?, Task> moveWithOptions;
    private readonly ICallGateSubscriber<ulong, float, float, bool, MovementOptions?, Task> followObject;
    private readonly ICallGateSubscriber<uint, CancellationToken, Task<(uint TerritoryId, Vector3 Position)[]>> locations;
    private readonly ICallGateSubscriber<(string Code, string Message, string Report)> lastFailure;
    private readonly ICallGateSubscriber<string> travelSettings;
    private readonly ICallGateSubscriber<Task> stopAsync;
    private readonly ICallGateSubscriber<object> stop;

    public MappingTheRealmIpc(IDalamudPluginInterface pluginInterface)
    {
        isReady = pluginInterface.GetIpcSubscriber<bool>("MappingTheRealm.IsReady");
        isPathingForCaller = pluginInterface.GetIpcSubscriber<bool>("MappingTheRealm.IsPathingForCaller");
        isMoving = pluginInterface.GetIpcSubscriber<bool>("MappingTheRealm.IsMoving");
        isPathfinding = pluginInterface.GetIpcSubscriber<bool>("MappingTheRealm.IsPathfinding");
        getMeshStatus = pluginInterface.GetIpcSubscriber<MeshStatus>("MappingTheRealm.GetMeshStatus");
        getJumpsEnabled = pluginInterface.GetIpcSubscriber<bool>("MappingTheRealm.GetJumpsEnabled");
        buildZone = pluginInterface.GetIpcSubscriber<uint, Task<bool>>("MappingTheRealm.BuildZone");
        buildJumps = pluginInterface.GetIpcSubscriber<Task>("MappingTheRealm.BuildJumps");
        getNavigationStatus = pluginInterface.GetIpcSubscriber<string>("MappingTheRealm.GetNavigationStatus");
        canFly = pluginInterface.GetIpcSubscriber<bool>("MappingTheRealm.CanFly");
        isLandable = pluginInterface.GetIpcSubscriber<Vector3, bool?>("MappingTheRealm.IsLandable");
        getMapFlagPosition = pluginInterface.GetIpcSubscriber<Vector3?>("MappingTheRealm.GetMapFlagPosition");
        getNearestPointOnMesh = pluginInterface.GetIpcSubscriber<Vector3, float, float, Vector3?>("MappingTheRealm.GetNearestPointOnMesh");
        getFloor = pluginInterface.GetIpcSubscriber<Vector3, bool, float, Vector3?>("MappingTheRealm.GetFloor");
        getWalkableGrid = pluginInterface.GetIpcSubscriber<Vector3, float, float, CancellationToken, Task<WalkableGrid?>>("MappingTheRealm.GetWalkableGrid");
        groundChanged = pluginInterface.GetIpcSubscriber<uint, Vector2, Vector2, object>("MappingTheRealm.GroundChanged");
        calculatePath = pluginInterface.GetIpcSubscriber<Vector3, Vector3, bool, CancellationToken, Task<Vector3[]>>("MappingTheRealm.CalculatePath");
        getPathDistance = pluginInterface.GetIpcSubscriber<Vector3, Vector3, bool, CancellationToken, Task<float?>>("MappingTheRealm.GetPathDistance");
        moveTo = pluginInterface.GetIpcSubscriber<Vector3, bool, Task>("MappingTheRealm.MoveTo");
        moveAlongPath = pluginInterface.GetIpcSubscriber<Vector3[], bool, Task>("MappingTheRealm.MoveAlongPath");
        getAddresses = pluginInterface.GetIpcSubscriber<Address[]>("MappingTheRealm.GetAddresses");
        getUnlocks = pluginInterface.GetIpcSubscriber<uint, Unlock[]>("MappingTheRealm.GetUnlocks");
        pathToAddress = pluginInterface.GetIpcSubscriber<int, Task>("MappingTheRealm.PathToAddress");
        pathToMapFlag = pluginInterface.GetIpcSubscriber<Task>("MappingTheRealm.PathToMapFlag");
        pathToNearestEnpc = pluginInterface.GetIpcSubscriber<uint[], MovementOptions?, Task>("MappingTheRealm.PathToNearestEnpc");
        pathToNearestInteractable = pluginInterface.GetIpcSubscriber<uint[], MovementOptions?, Task>("MappingTheRealm.PathToNearestInteractable");
        buildFishingSpots = pluginInterface.GetIpcSubscriber<Task<int>>("MappingTheRealm.BuildFishingSpots");
        getFishingWaterBodies = pluginInterface.GetIpcSubscriber<uint, uint[]>("MappingTheRealm.GetFishingWaterBodies");
        travelToFishingWaterBody = pluginInterface.GetIpcSubscriber<uint, uint, Task>("MappingTheRealm.TravelToFishingWaterBody");
        version = pluginInterface.GetIpcSubscriber<int>("MappingTheRealm.ApiVersion");
        simulate = pluginInterface.GetIpcSubscriber<uint, Vector3, CancellationToken, Task<string>>("MappingTheRealm.SimulateRoute");
        profiles = pluginInterface.GetIpcSubscriber<string[]>("MappingTheRealm.GetProfiles");
        landmarks = pluginInterface.GetIpcSubscriber<uint,Task<Dictionary<uint,string>>>("MappingTheRealm.GetLandmarks");
        landmarkAreas = pluginInterface.GetIpcSubscriber<uint,uint,Task<(Vector3,Vector3,float,bool)[]>>("MappingTheRealm.GetLandmarkAreas");
        landmarkIds = pluginInterface.GetIpcSubscriber<uint,Vector3,Task<uint[]>>("MappingTheRealm.LandmarksAt");
        travelLandmark = pluginInterface.GetIpcSubscriber<uint,uint,Task>("MappingTheRealm.TravelToLandmark");
        addArea = pluginInterface.GetIpcSubscriber<uint,Vector2[],float,byte,float,Task<string>>("MappingTheRealm.AddAvoidanceArea");
        removeArea = pluginInterface.GetIpcSubscriber<string,Task<bool>>("MappingTheRealm.RemoveAvoidanceArea");
        isPathing = pluginInterface.GetIpcSubscriber<bool>("MappingTheRealm.IsPathing");
        pathToTerritory = pluginInterface.GetIpcSubscriber<uint, MovementOptions?, Task>("MappingTheRealm.PathToTerritory");
        pathTo = pluginInterface.GetIpcSubscriber<uint, Vector3, MovementOptions?, Task>("MappingTheRealm.PathTo");
        pathToAllowPartial = pluginInterface.GetIpcSubscriber<uint, Vector3, MovementOptions?, Task<PartialPathResult>>("MappingTheRealm.PathToAllowPartial");
        pathToArea = pluginInterface.GetIpcSubscriber<uint, Vector3, float, bool, MovementOptions?, Task>("MappingTheRealm.PathToArea");
        getMovementPolicy = pluginInterface.GetIpcSubscriber<MovementPolicy>("MappingTheRealm.GetMovementPolicy");
        pathToHousing = pluginInterface.GetIpcSubscriber<uint, Vector3, int, MovementOptions?, Task>("MappingTheRealm.PathToHousing");
        pathToHousingPlot = pluginInterface.GetIpcSubscriber<uint, int, int, MovementOptions?, Task>("MappingTheRealm.PathToHousingPlot");
        pathToInteractable = pluginInterface.GetIpcSubscriber<uint, Vector3, uint, float, MovementOptions?, Task>("MappingTheRealm.PathToInteractable");
        pathToInteractableById = pluginInterface.GetIpcSubscriber<uint, uint, float, MovementOptions?, Task>("MappingTheRealm.PathToInteractableById");
        pathToAnyInteractable = pluginInterface.GetIpcSubscriber<uint, Vector3, uint[], MovementOptions?, Task>("MappingTheRealm.PathToAnyInteractable");
        pathToHousingInteractable = pluginInterface.GetIpcSubscriber<uint, Vector3, uint, int, MovementOptions?, Task>("MappingTheRealm.PathToHousingInteractable");
        pathToEnpc = pluginInterface.GetIpcSubscriber<uint, MovementOptions?, Task>("MappingTheRealm.PathToEnpc");
        getMenders = pluginInterface.GetIpcSubscriber<CancellationToken, Task<Mender[]>>("MappingTheRealm.GetMenders");
        pathToNearestMender = pluginInterface.GetIpcSubscriber<MovementOptions?, Task>("MappingTheRealm.PathToNearestMender");
        visitWorld = pluginInterface.GetIpcSubscriber<uint, Task>("MappingTheRealm.VisitWorld");
        missingRegions = pluginInterface.GetIpcSubscriber<uint, Task<byte[]>>("MappingTheRealm.GetUndiscoveredRegions");
        exploreRegion = pluginInterface.GetIpcSubscriber<uint, byte, Task>("MappingTheRealm.ExploreRegion");
        canReach = pluginInterface.GetIpcSubscriber<uint, Vector3, CancellationToken, MovementOptions?, Task<bool>>("MappingTheRealm.CanReach");
        pathToNearestEobj = pluginInterface.GetIpcSubscriber<uint[], MovementOptions?, Task>("MappingTheRealm.PathToNearestEobj");
        findClosestDestination = pluginInterface.GetIpcSubscriber<(uint TerritoryId, Vector3 Position)[], CancellationToken, Task<int>>(
            "MappingTheRealm.FindClosestDestination");
        followNpc = pluginInterface.GetIpcSubscriber<uint, float, float, Task>("MappingTheRealm.FollowNpc");
        apartment = pluginInterface.GetIpcSubscriber<uint, int, bool, int, MovementOptions?, Task>("MappingTheRealm.PathToApartment");
        vesper = pluginInterface.GetIpcSubscriber<MovementOptions?, Task>("MappingTheRealm.TravelToVesperBay");
        moveWithOptions = pluginInterface.GetIpcSubscriber<Vector3, bool, MovementOptions?, Task>("MappingTheRealm.MoveToWithOptions");
        followObject = pluginInterface.GetIpcSubscriber<ulong, float, float, bool, MovementOptions?, Task>("MappingTheRealm.FollowObject");
        locations = pluginInterface.GetIpcSubscriber<uint, CancellationToken, Task<(uint TerritoryId, Vector3 Position)[]>>("MappingTheRealm.GetObjectLocations");
        lastFailure = pluginInterface.GetIpcSubscriber<(string Code, string Message, string Report)>("MappingTheRealm.GetLastRouteFailure");
        travelSettings = pluginInterface.GetIpcSubscriber<string>("MappingTheRealm.GetTravelSettings");
        stopAsync = pluginInterface.GetIpcSubscriber<Task>("MappingTheRealm.StopAsync");
        stop = pluginInterface.GetIpcSubscriber<object>("MappingTheRealm.Stop");
    }

    public bool IsAvailable => version.HasFunction;
    public int ApiVersion => version.InvokeFunc();
    public bool IsReady => isReady.InvokeFunc();
    public bool IsPathingForCaller => isPathingForCaller.InvokeFunc();
    public bool IsMoving => isMoving.InvokeFunc();
    public bool IsPathfinding => isPathfinding.InvokeFunc();
    public MeshStatus GetMeshStatus() => getMeshStatus.InvokeFunc();
    public bool GetJumpsEnabled() => getJumpsEnabled.InvokeFunc();
    public Task<bool> BuildZoneAsync(uint territoryId) => buildZone.InvokeFunc(territoryId);
    public Task BuildJumpsAsync() => buildJumps.InvokeFunc();
    public string GetNavigationStatus() => getNavigationStatus.InvokeFunc();
    public bool CanFly => canFly.InvokeFunc();
    public bool? IsLandable(Vector3 point) => isLandable.InvokeFunc(point);
    public Vector3? GetMapFlagPosition() => getMapFlagPosition.InvokeFunc();
    public Vector3? GetNearestPointOnMesh(Vector3 point, float horizontalRange = 5, float verticalRange = 5) =>
        getNearestPointOnMesh.InvokeFunc(point, horizontalRange, verticalRange);
    public Vector3? GetFloor(Vector3 point, bool allowUnreachable = false, float radius = 5) =>
        getFloor.InvokeFunc(point, allowUnreachable, radius);

    public Task<WalkableGrid?> GetWalkableGridAsync(Vector3 center, float radius = 30, float cellSize = 0.5f, CancellationToken token = default) =>
        getWalkableGrid.InvokeFunc(center, radius, cellSize, token);

    public event Action<uint, Vector2, Vector2> GroundChanged
    {
        add => groundChanged.Subscribe(value);
        remove => groundChanged.Unsubscribe(value);
    }

    public Task<Vector3[]> CalculatePathAsync(Vector3 from, Vector3 to, bool fly, CancellationToken token = default) =>
        calculatePath.InvokeFunc(from, to, fly, token);

    public Task<float?> GetPathDistanceAsync(Vector3 from, Vector3 to, bool fly, CancellationToken token = default) =>
        getPathDistance.InvokeFunc(from, to, fly, token);

    public Task MoveToAsync(Vector3 point, bool fly, CancellationToken token = default) =>
        RunRouteAsync(() => moveTo.InvokeFunc(point, fly), token);

    public Task MoveAlongPathAsync(Vector3[] points, bool fly, CancellationToken token = default) =>
        RunRouteAsync(() => moveAlongPath.InvokeFunc(points, fly), token);

    public Address[] GetAddresses() => getAddresses.InvokeFunc();
    public Unlock[] GetUnlocks(uint territoryId) => getUnlocks.InvokeFunc(territoryId);
    public Task PathToAddressAsync(int id, CancellationToken token = default) =>
        RunRouteAsync(() => pathToAddress.InvokeFunc(id), token);

    public Task PathToMapFlagAsync(CancellationToken token = default) =>
        RunRouteAsync(() => pathToMapFlag.InvokeFunc(), token);

    public Task PathToNearestEnpcAsync(uint[] ids, CancellationToken token = default, MovementOptions? options = null) =>
        RunRouteAsync(() => pathToNearestEnpc.InvokeFunc(ids, options), token);

    public Task PathToNearestInteractableAsync(uint[] ids, CancellationToken token = default, MovementOptions? options = null) =>
        RunRouteAsync(() => pathToNearestInteractable.InvokeFunc(ids, options), token);

    public Task<int> BuildFishingSpotsAsync() => buildFishingSpots.InvokeFunc();
    public uint[] GetFishingWaterBodies(uint territory) => getFishingWaterBodies.InvokeFunc(territory);
    public Task TravelToFishingWaterBodyAsync(uint territory, uint waterBody, CancellationToken token = default) =>
        RunRouteAsync(() => travelToFishingWaterBody.InvokeFunc(territory, waterBody), token);

    public Task<string> SimulateRouteAsync(uint territory, Vector3 point, CancellationToken token = default)
    {
        RequireVersion();
        return simulate.InvokeFunc(territory, point, token);
    }

    public string[] GetProfiles() { RequireVersion(); return profiles.InvokeFunc(); }
    public Task<Dictionary<uint,string>> GetLandmarksAsync(uint territory)
    {
        RequireVersion();
        return landmarks.InvokeFunc(territory);
    }
    public Task<(Vector3 Center,Vector3 Size,float Yaw,bool Cylinder)[]> GetLandmarkAreasAsync(uint territory,uint place)
    {
        RequireVersion();
        return landmarkAreas.InvokeFunc(territory,place);
    }
    public Task<uint[]> LandmarksAtAsync(uint territory,Vector3 point)
    {
        RequireVersion();
        return landmarkIds.InvokeFunc(territory,point);
    }
    public Task TravelToLandmarkAsync(uint territory,uint place,CancellationToken token=default) =>
        RunRouteAsync(()=>travelLandmark.InvokeFunc(territory,place),token);

    public Task<string> AddAvoidanceAreaAsync(uint territory,Vector2[] points,float radius,byte modes=3,float penalty=0)
    {
        RequireVersion();
        return addArea.InvokeFunc(territory,points,radius,modes,penalty);
    }
    public Task<bool> RemoveAvoidanceAreaAsync(string id)
    {
        RequireVersion();
        return removeArea.InvokeFunc(id);
    }
    public bool IsPathing => isPathing.InvokeFunc();

    public Task PathToTerritoryAsync(uint territory, CancellationToken token,
        MovementOptions? movementOptions = null) =>
        RunRouteAsync(() => pathToTerritory.InvokeFunc(territory, movementOptions), token);

    public Task PathToAsync(uint territory, Vector3 position, CancellationToken token,
        MovementOptions? movementOptions = null) =>
        RunRouteAsync(() => pathTo.InvokeFunc(territory, position, movementOptions), token);

    public async Task<PartialPathResult> PathToAllowPartialAsync(uint territory, Vector3 position, CancellationToken token,
        MovementOptions? movementOptions = null)
    {
        token.ThrowIfCancellationRequested();
        RequireVersion();
        var route = pathToAllowPartial.InvokeFunc(territory, position, movementOptions);
        await WaitForRouteAsync(route, Stop, token);
        return await route;
    }

    public Task PathToAreaAsync(uint territory, Vector3 center, float radius, bool includeHeight, CancellationToken token,
        MovementOptions? movementOptions = null) =>
        RunRouteAsync(() => pathToArea.InvokeFunc(territory, center, radius, includeHeight, movementOptions), token);

    public Task PathToHousingAsync(uint territory, Vector3 position, int ward, CancellationToken token,
        MovementOptions? movementOptions = null) =>
        RunRouteAsync(() => pathToHousing.InvokeFunc(territory, position, ward, movementOptions), token);

    public Task PathToApartmentAsync(uint territory, int ward, bool subdivision, int room, CancellationToken token = default,
        MovementOptions? movementOptions = null) =>
        RunRouteAsync(() => apartment.InvokeFunc(territory, ward, subdivision, room, movementOptions), token);

    public Task TravelToVesperBayAsync(CancellationToken token = default, MovementOptions? movementOptions = null) =>
        RunRouteAsync(() => vesper.InvokeFunc(movementOptions), token);

    public Task PathToHousingPlotAsync(uint territory, int ward, int plot, CancellationToken token,
        MovementOptions? movementOptions = null) =>
        RunRouteAsync(() => pathToHousingPlot.InvokeFunc(territory, ward, plot, movementOptions), token);

    public Task PathToInteractableAsync(uint territory, Vector3 position, uint baseId, CancellationToken token, float range = 0,
        MovementOptions? movementOptions = null) =>
        RunRouteAsync(() => pathToInteractable.InvokeFunc(territory, position, baseId, range, movementOptions), token);

    public Task PathToInteractableAsync(uint territory, uint baseId, CancellationToken token, float range = 0,
        MovementOptions? movementOptions = null) =>
        RunRouteAsync(() => pathToInteractableById.InvokeFunc(territory, baseId, range, movementOptions), token);

    public Task PathToAnyInteractableAsync(uint territory, Vector3 position, uint[] baseIds, CancellationToken token,
        MovementOptions? movementOptions = null) =>
        RunRouteAsync(() => pathToAnyInteractable.InvokeFunc(territory, position, baseIds, movementOptions), token);

    public Task PathToHousingInteractableAsync(uint territory, Vector3 position, uint baseId, int ward, CancellationToken token,
        MovementOptions? movementOptions = null) =>
        RunRouteAsync(() => pathToHousingInteractable.InvokeFunc(territory, position, baseId, ward, movementOptions), token);

    public Task PathToEnpcAsync(uint enpcId, CancellationToken token,
        MovementOptions? movementOptions = null) =>
        RunRouteAsync(() => pathToEnpc.InvokeFunc(enpcId, movementOptions), token);

    public Task PathToNearestEobjAsync(uint[] eobjIds, CancellationToken token,
        MovementOptions? movementOptions = null) =>
        RunRouteAsync(() => pathToNearestEobj.InvokeFunc(eobjIds, movementOptions), token);

    public Task<Mender[]> GetMendersAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RequireVersion();
        return getMenders.InvokeFunc(token).WaitAsync(token);
    }

    public Task PathToNearestMenderAsync(CancellationToken token, MovementOptions? movementOptions = null) =>
        RunRouteAsync(() => pathToNearestMender.InvokeFunc(movementOptions), token);

    public Task VisitWorldAsync(uint worldId, CancellationToken token) =>
        RunRouteAsync(() => visitWorld.InvokeFunc(worldId), token);

    public Task<byte[]> GetUndiscoveredRegionsAsync(uint territoryId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RequireVersion();
        return missingRegions.InvokeFunc(territoryId).WaitAsync(token);
    }

    public Task ExploreRegionAsync(uint territoryId, byte region, CancellationToken token) =>
        RunRouteAsync(() => exploreRegion.InvokeFunc(territoryId, region), token);

    public Task<int> FindClosestDestinationAsync((uint TerritoryId, Vector3 Position)[] destinations, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RequireVersion();
        return findClosestDestination.InvokeFunc(destinations, token).WaitAsync(token);
    }

    public Task<bool> CanReachAsync(uint territory, Vector3 position, CancellationToken token,
        MovementOptions? movementOptions = null)
    {
        token.ThrowIfCancellationRequested();
        RequireVersion();
        return canReach.InvokeFunc(territory, position, token, movementOptions).WaitAsync(token);
    }

    public MovementPolicy GetMovementPolicy()
    {
        RequireVersion();
        return getMovementPolicy.InvokeFunc();
    }

    private async Task RunRouteAsync(Func<Task> start, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RequireVersion();
        await WaitForRouteAsync(start(), Stop, token);
    }

    internal static async Task WaitForRouteAsync(Task route, Action stop, CancellationToken token)
    {
        var wait = route.WaitAsync(token);
        using var cancellation = token.Register(() => { if (!route.IsCompleted) stop(); });
        await wait;
    }

    private void RequireVersion()
    {
        if (ApiVersion < 1)
            throw new InvalidOperationException("This call requires MappingTheRealm IPC version 1 or later.");
    }

    public Task MoveToAsync(Vector3 point, bool fly, CancellationToken token, MovementOptions options) =>
        RunRouteAsync(() => moveWithOptions.InvokeFunc(point, fly, options), token);

    public Task FollowObjectAsync(ulong objectId, float minDistance, float maxDistance, bool approachOnly = false,
        CancellationToken token = default, MovementOptions? options = null) =>
        RunRouteAsync(() => followObject.InvokeFunc(objectId, minDistance, maxDistance, approachOnly, options), token);

    public Task<(uint TerritoryId, Vector3 Position)[]> GetObjectLocationsAsync(uint baseId, CancellationToken token = default) =>
        locations.InvokeFunc(baseId, token);

    public (string Code, string Message, string Report) GetLastRouteFailure() => lastFailure.InvokeFunc();
    public string GetTravelSettings() => travelSettings.InvokeFunc();

    public Task FollowNpcAsync(uint baseId, float minDistance, float maxDistance, CancellationToken token = default) =>
        RunRouteAsync(() => followNpc.InvokeFunc(baseId, minDistance, maxDistance), token);

    public Task StopAsync()
    {
        RequireVersion();
        return stopAsync.InvokeFunc();
    }

    public void Stop()
    {
        try { stop.InvokeAction(); }
        catch (IpcNotReadyError) { }
    }
}
