using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using System;

namespace PandorasBox.Helpers;

/// <summary>Every hook goes through MinHook, which frees its memory when the hook is disposed.</summary>
// Dalamud's default backend, Reloaded, never frees the jump buffers it puts by each detour, so enough plugin
// reloads run out of room and hooks fail with "Unable to find memory location to fit MemoryBuffer".
internal static unsafe class GameHooks {
    private const IGameInteropProvider.HookBackend Backend = IGameInteropProvider.HookBackend.MinHook;

    public static Hook<T> FromAddress<T>(nint address, T detour) where T : Delegate
        => Svc.Hook.HookFromAddress(address, detour, Backend);

    public static Hook<T> FromAddress<T>(void* address, T detour) where T : Delegate
        => Svc.Hook.HookFromAddress((nint)address, detour, Backend);

    public static Hook<T> FromSignature<T>(string signature, T detour) where T : Delegate
        => Svc.Hook.HookFromSignature(signature, detour, Backend);
}
