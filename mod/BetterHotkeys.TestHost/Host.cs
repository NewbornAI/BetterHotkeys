// Test-only loader for the Better Hotkeys harness. Never shipped.
//
// BepInEx loads plugins once, at game start: without this, every rebuild of BetterHotkeys.dll or of the test plugin
// meant quitting and relaunching the game (about a minute and a half). With it, tools/run_tests.sh installs only
// this host; the host loads BetterHotkeys.dll and BetterHotkeys.Tests.dll from BepInEx/config/BetterHotkeys.Tests/host/
// as bytes, into an AssemblyLoadContext of their own (one per build, so the same assembly names load again), and
// when host/generation changes while the harness is idle it unloads them (each undoes its Harmony patches, key
// bindings and UI) and loads the new builds into the same game.
//
// IL2CPP types register once per process, so the hosted plugins add no MonoBehaviour: the host's own HostPump
// calls their HostTick every frame. Inert (like the test plugin) unless the harness's run.json exists.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;

namespace BetterHotkeys.TestHost;

[BepInPlugin(Guid, "Better Hotkeys Test Host", "0.1.0")]
public class Host : BasePlugin
{
    public const string Guid = "dow4.betterhotkeys.testhost";
    internal static ManualLogSource L;
    private static string Dir => Path.Combine(Paths.ConfigPath, "BetterHotkeys.Tests");
    private static string HostDir => Path.Combine(Dir, "host");
    private static string _hostHash;

    private static string _generation;
    private static int _count;
    private static float _nextPoll, _nextErrorLog;
    private static bool _started;
    private static Action _modTick, _testTick, _modUnload, _testUnload;
    private static Func<bool> _canReload;
    private static readonly List<BasePlugin> Keep = new();

    public override void Load()
    {
        L = Log;
        if (!File.Exists(Path.Combine(Dir, "run.json")))
        {
            L.LogInfo("No run request: test host inert.");
            return;
        }
        _hostHash = Hash(File.ReadAllBytes(typeof(Host).Assembly.Location));
        try
        {
            ProfileGuard.Install();
            NoGraphics.Install();
        }
        catch (Exception e)
        {
            // Without the guard a test could count for the player's profile: no test runs. run_tests.sh reads this file.
            L.LogError($"Not running any test: {e}");
            File.WriteAllText(Path.Combine(Dir, "fatal.txt"), e.ToString());
            return;
        }
        AddComponent<HostPump>();
        LoadGeneration();
    }

    internal static void Tick()
    {
        if (!_started)
        {
            _started = true;
            if (NoGraphics.On) VirtualInput.Add();
        }
        ProfileGuard.Tick(_canReload != null && _canReload());
        if (Time.realtimeSinceStartup >= _nextPoll)
        {
            _nextPoll = Time.realtimeSinceStartup + 1f;
            try
            {
                var g = ReadGeneration();
                if (g != null && g != _generation && (_canReload == null || _canReload()))
                {
                    UnloadBuild();
                    LoadGeneration();
                }
            }
            catch (Exception e) { L.LogError($"Reload failed: {e}"); }
        }
        Call(_modTick, "mod");
        Call(_testTick, "test plugin");
    }

    private static void Call(Action a, string who)
    {
        if (a == null) return;
        try { a(); }
        catch (Exception e)
        {
            if (Time.realtimeSinceStartup < _nextErrorLog) return;
            _nextErrorLog = Time.realtimeSinceStartup + 5f;
            L.LogError($"{who} tick: {e}");
        }
    }

    private static string ReadGeneration()
    {
        var p = Path.Combine(HostDir, "generation");
        return File.Exists(p) ? File.ReadAllText(p).Trim() : null;
    }

    private sealed class BuildContext : AssemblyLoadContext
    {
        public readonly Dictionary<string, Assembly> Own = new();
        public BuildContext(string name) : base(name) { }
        // The build's own assemblies by name (the tests reference the mod); everything else (BepInEx, Harmony, the
        // game's interop assemblies) from the default context, shared by every build.
        protected override Assembly Load(AssemblyName name) => Own.TryGetValue(name.Name ?? "", out var a) ? a : null;

        public Assembly Add(string dll)
        {
            using var code = new MemoryStream(File.ReadAllBytes(dll));
            var pdb = Path.ChangeExtension(dll, ".pdb");
            using var symbols = File.Exists(pdb) ? new MemoryStream(File.ReadAllBytes(pdb)) : null;
            var a = LoadFromStream(code, symbols);
            Own[a.GetName().Name!] = a;
            return a;
        }
    }

    private static void LoadGeneration()
    {
        var modDll = Path.Combine(HostDir, "BetterHotkeys.dll");
        var testDll = Path.Combine(HostDir, "BetterHotkeys.Tests.dll");
        _generation = ReadGeneration();
        if (!File.Exists(modDll) || !File.Exists(testDll))
        {
            L.LogError($"No builds in {HostDir}: nothing loaded.");
            return;
        }
        _count++;
        var ctx = new BuildContext($"BetterHotkeys build {_count}");
        var mod = ctx.Add(modDll);
        var tests = ctx.Add(testDll);

        var plugin = mod.GetType("BetterHotkeys.Plugin", true)!;
        plugin.GetField("Hosted")!.SetValue(null, true);
        var fail = Path.Combine(HostDir, "fail_patches"); // FAIL_PATCHES of tools/run_tests.sh
        plugin.GetField("HostFailPatches")?.SetValue(null, File.Exists(fail) ? File.ReadAllText(fail).Trim() : null);
        var modPlugin = (BasePlugin)Activator.CreateInstance(plugin)!;
        modPlugin.Load();
        _modTick = Method<Action>(plugin, "HostTick");
        _modUnload = Method<Action>(plugin, "HostUnload");

        var tp = tests.GetType("BetterHotkeys.Tests.TestPlugin", true)!;
        tp.GetField("Hosted")!.SetValue(null, true);
        tp.GetField("HostedTestHash")!.SetValue(null, Hash(File.ReadAllBytes(testDll)));
        tp.GetField("HostedModHash")!.SetValue(null, Hash(File.ReadAllBytes(modDll)));
        tp.GetField("HostedHostHash")!.SetValue(null, _hostHash);
        var testPlugin = (BasePlugin)Activator.CreateInstance(tp)!;
        testPlugin.Load();
        _testTick = Method<Action>(tp, "HostTick");
        _testUnload = Method<Action>(tp, "HostUnload");
        _canReload = Method<Func<bool>>(tp, "HostCanReload");
        Keep.Add(modPlugin);
        Keep.Add(testPlugin);
        L.LogInfo($"Loaded build {_count} (generation {_generation}).");
        CheckPatches();
    }

    private static T Method<T>(Type t, string name) where T : Delegate =>
        (T)Delegate.CreateDelegate(typeof(T), t.GetMethod(name, BindingFlags.Public | BindingFlags.Static)!);

    private static void UnloadBuild()
    {
        L.LogInfo($"Unloading build {_count} for generation {ReadGeneration()}.");
        var test = _testUnload; var mod = _modUnload;
        _modTick = _testTick = _modUnload = _testUnload = null;
        _canReload = null;
        try { test?.Invoke(); } catch (Exception e) { L.LogError($"Test plugin unload: {e}"); }
        try { mod?.Invoke(); } catch (Exception e) { L.LogError($"Mod unload: {e}"); }
    }

    /// <summary>A method patched twice by the same owner means an old build's patches survived: its code would run too.</summary>
    private static void CheckPatches()
    {
        try
        {
            var methods = Harmony.GetAllPatchedMethods().ToList();
            var doubled = new List<string>();
            foreach (var m in methods)
            {
                var info = Harmony.GetPatchInfo(m);
                if (info == null) continue;
                var all = info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers)
                    .Where(p => p.owner.StartsWith("dow4.betterhotkeys"));
                foreach (var g in all.GroupBy(p => (p.owner, p.PatchMethod.DeclaringType?.FullName, p.PatchMethod.Name)).Where(g => g.Count() > 1))
                    doubled.Add($"{m.DeclaringType?.Name}.{m.Name} ({g.Key.owner}, {g.Count()}x)");
            }
            if (doubled.Count > 0) L.LogError($"Patches applied more than once after a reload: {string.Join(", ", doubled)}");
            else L.LogInfo($"Patches: {methods.Count} methods, each patch once.");
        }
        catch (Exception e) { L.LogWarning($"Patch check: {e.Message}"); }
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}

public class HostPump : MonoBehaviour
{
    private void Update() => Host.Tick();
}
