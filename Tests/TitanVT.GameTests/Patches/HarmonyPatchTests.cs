using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Assets.Scripts;
using Assets.Scripts.Atmospherics;
using Assets.Scripts.GridSystem;
using Assets.Scripts.Inventory;
using Assets.Scripts.Objects;
using Assets.Scripts.Objects.Entities;
using Assets.Scripts.Objects.Items;
using Assets.Scripts.Objects.Structures;
using Assets.Scripts.Sound;
using TerrainSystem;
using TitanVT.MethaneTempest;
using TitanVT.MethaneTempest.Patches;
using TitanVT.Sea.Patches;
using TitanVT.Tests.Shared;
using Weather;
using Xunit;

namespace TitanVT.GameTests.Patches;

/// Check that each Harmony patch has an unambiguous target and that its arguments bind in this game
/// version. The tests reproduce Harmony's binding rules through reflection. The mod applies the
/// patches inside Unity.
public class HarmonyPatchTests
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
        | BindingFlags.Static | BindingFlags.DeclaredOnly;
    static readonly string[] PatchMethods = { "Prefix", "Postfix", "Transpiler", "Finalizer" };

    public static IEnumerable<object[]> Patches() =>
        typeof(TitanPlugin).Assembly.GetTypes()
            .Where(t => Attributes(t).Any())
            .OrderBy(t => t.FullName)
            .Select(t => new object[] { t });

    static IEnumerable<CustomAttributeData> Attributes(Type t) =>
        t.GetCustomAttributesData()
            .Where(a => a.AttributeType.FullName == "HarmonyLib.HarmonyPatch");

    /// What the class's [HarmonyPatch] attributes name, merged as Harmony merges them.
    static (Type type, string name, int kind, Type[] args) Declared(Type patch)
    {
        Type type = null;
        string name = null;
        // HarmonyLib.MethodType: Normal, Getter, Setter, Constructor, StaticConstructor
        int kind = 0;
        Type[] args = null;
        foreach (var a in Attributes(patch))
            foreach (var arg in a.ConstructorArguments)
            {
                if (arg.Value is Type t) type = t;
                else if (arg.Value is string s) name = s;
                else if (arg.ArgumentType.FullName == "HarmonyLib.MethodType")
                    kind = (int)arg.Value;
                else if (arg.Value is IReadOnlyCollection<CustomAttributeTypedArgument> list)
                    args = list.Select(x => (Type)x.Value).ToArray();
            }
        return (type, name, kind, args);
    }

    /// The method Harmony would patch, searching the type and then its bases, like AccessTools.
    static MethodBase Target(Type patch)
    {
        var (type, name, kind, args) = Declared(patch);
        Assert.True(type != null, $"{patch.Name}: no type to patch");
        for (var t = type; t != null; t = t.BaseType)
        {
            if (kind is 1 or 2)
            {
                var property = t.GetProperty(name, All);
                if (property == null) continue;
                var accessor = kind == 1
                    ? property.GetGetMethod(true)
                    : property.GetSetMethod(true);
                Assert.True(accessor != null,
                    $"{patch.Name}: {t.Name}.{name} has no {(kind == 1 ? "getter" : "setter")}");
                return accessor;
            }
            Assert.True(kind == 0, $"{patch.Name}: method type {kind} is not checked here");
            var candidates = t.GetMethods(All).Where(m => m.Name == name)
                .Where(m => args == null || m.GetParameters().Select(p => p.ParameterType)
                    .SequenceEqual(args))
                .ToList();
            if (candidates.Count == 0) continue;
            Assert.True(candidates.Count == 1,
                $"{patch.Name}: {t.Name}.{name} has {candidates.Count} overloads; " +
                "name the argument types");
            return candidates[0];
        }
        Assert.Fail($"{patch.Name}: {type.FullName}.{name} not found");
        return null;
    }

    [Fact]
    public void FindsThePatches()
    {
        // A sanity check on the discovery above: the mod has at least this many.
        Assert.True(Patches().Count() >= 37, $"only {Patches().Count()} patch classes found");
    }

    [Theory]
    [MemberData(nameof(Patches))]
    public void TargetExists(Type patch)
    {
        Assert.NotNull(Target(patch));
    }

    [Theory]
    [MemberData(nameof(Patches))]
    public void PatchArgumentsBind(Type patch)
    {
        var target = Target(patch);
        var methods = patch.GetMethods(BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Static).Where(m => PatchMethods.Contains(m.Name)).ToList();
        Assert.NotEmpty(methods);

        var targetParameters = target.GetParameters();
        var returnType = target is MethodInfo mi ? mi.ReturnType : typeof(void);
        foreach (var m in methods)
        {
            Assert.True(m.IsStatic, $"{m.Name} must be static");
            if (m.Name == "Prefix")
                Assert.True(m.ReturnType == typeof(void) || m.ReturnType == typeof(bool),
                    $"Prefix returns {m.ReturnType}");
            if (m.Name == "Postfix")
                Assert.True(m.ReturnType == typeof(void), $"Postfix returns {m.ReturnType}");

            foreach (var p in m.GetParameters())
            {
                var type = p.ParameterType.IsByRef
                    ? p.ParameterType.GetElementType()
                    : p.ParameterType;
                string where = $"{patch.FullName}.{m.Name}({p.Name}) " +
                    $"on {target.DeclaringType.Name}.{target.Name}";
                switch (p.Name)
                {
                    case "__instance":
                        Assert.False(target.IsStatic, $"{where}: the target is static");
                        Assert.True(type.IsAssignableFrom(target.DeclaringType),
                            $"{where}: {type.Name} is not a {target.DeclaringType.Name}");
                        break;
                    case "__result":
                        Assert.True(returnType != typeof(void),
                            $"{where}: the target returns nothing");
                        Assert.True(type == returnType || type == typeof(object),
                            $"{where}: {type.Name}, the target returns {returnType.Name}");
                        if (m.Name == "Prefix")
                            Assert.True(p.ParameterType.IsByRef,
                                $"{where}: a prefix sets the result only by ref");
                        break;
                    case "__state":
                    case "__originalMethod":
                    case "__args":
                    case "__runOriginal":
                        break;
                    case "instructions":
                    case "generator":
                        Assert.True(m.Name == "Transpiler",
                            $"{where}: only a transpiler takes {p.Name}");
                        break;
                    default:
                        if (p.Name.StartsWith("___"))
                        {
                            string field = p.Name.Substring(3);
                            Assert.True(FindField(target.DeclaringType, field) != null,
                                $"{where}: no field {field}");
                            break;
                        }
                        var match = targetParameters.FirstOrDefault(tp => tp.Name == p.Name);
                        var names = targetParameters.Select(tp => tp.Name);
                        Assert.True(match != null,
                            $"{where}: the target has no argument {p.Name} " +
                            $"(it has {string.Join(", ", names)})");
                        var targetType = match.ParameterType.IsByRef
                            ? match.ParameterType.GetElementType()
                            : match.ParameterType;
                        Assert.True(type == targetType || type == typeof(object),
                            $"{where}: {type.Name}, the target takes {targetType.Name}");
                        break;
                }
            }
        }
    }

    /// The wading transpiler caps the value the walk reads from the suit's speed getter: that call
    /// has to be in the method still, or the patch quietly does nothing.
    [Fact]
    public void WadePatchFindsSuitSpeed()
    {
        var target = Target(typeof(MovementController_MovementHandler_WadePatch));
        AssertCalls(target, MovementController_MovementHandler_WadePatch.SpeedGetter);
    }

    [Theory]
    [InlineData(typeof(VoxelTerrain), nameof(VoxelTerrain.SetDensityWorldSpace))]
    [InlineData(typeof(VoxelTerrain.VoxelChangeEvent), "Execute")]
    public void LocalAndReplicatedMiningReachFloodUpdate(Type type, string method)
    {
        var target = Target(typeof(VoxelTerrain_ApplyVoxelWorldEffects_Patch));
        AssertCalls(type.GetMethod(method, All), target.Name, target.DeclaringType);
    }

    [Fact]
    public void DoorChangesReachTheAirStateHook()
    {
        var target = Target(typeof(GridController_UpdateAirState_Patch));
        AssertCalls(typeof(Door).GetMethod(nameof(Door.OnInteractableUpdated), All), target.Name,
            target.DeclaringType);
    }

    static void AssertCalls(MethodBase target, string name, Type owner = null)
    {
        Assert.NotNull(target);
        var il = target.GetMethodBody().GetILAsByteArray();
        bool found = false;
        for (int i = 0; i + 4 < il.Length && !found; i++)
        {
            if (il[i] != 0x6F && il[i] != 0x28) continue;   // callvirt, call
            try
            {
                var m = target.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1));
                found = m.Name == name && (owner == null || m.DeclaringType == owner);
            }
            catch (Exception) { }   // the byte was an operand, not a call
        }
        Assert.True(found, $"{target.DeclaringType.Name}.{target.Name} no longer calls {name}");
    }

    static FieldInfo FindField(Type type, string name)
    {
        for (var t = type; t != null; t = t.BaseType)
        {
            var f = t.GetField(name, All);
            if (f != null) return f;
        }
        return null;
    }

    /// Fields the mod reads by name, through reflection or AccessTools field refs: the mod's own
    /// name constants. (A new by-name lookup needs its constant added here.)
    public static IEnumerable<object[]> FieldsByName() => new[]
    {
        new object[] { typeof(PlanetaryAtmosphereSimulation), WeatherConstants.GlobalGasMixField,
            typeof(GlobalGasMix), true },
        new object[] { typeof(PlanetaryAtmosphereSimulation), WeatherConstants.LiquidCloudsField,
            typeof(GlobalGasMix), true },
        new object[] { typeof(PlanetaryAtmosphereSimulation), WeatherConstants.IceCloudsField,
            typeof(GlobalGasMix), true },
        new object[] { typeof(PlanetaryAtmosphereSimulation), WeatherConstants.IceCapsField,
            typeof(GlobalGasMix), true },
        new object[] { typeof(WeatherManager),
            WeatherManager_ManagerUpdate_UnderwaterPatch.PostEffectField,
            typeof(StormPostEffect), false },
        new object[] { typeof(MovementController),
            MovementController_PhysicsUpdate_SwimPatch.IsGroundField, typeof(bool), false },
        new object[] { typeof(MovementController),
            MovementController_PhysicsUpdate_SwimPatch.NearGroundField, typeof(bool), false },
        new object[] { typeof(Jetpack),
            Jetpack_CalculateHeightEfficiency_Patch.HeightEfficiencyField, typeof(float), false },
        new object[] { typeof(AtmosphericAudioHandler),
            AtmosphericAudioHandler_ManageWindAudio_Patch.StormField,
            typeof(StaticAudioSource), false },
        new object[] { typeof(AtmosphericAudioHandler),
            AtmosphericAudioHandler_ManageWindAudio_Patch.StormShelteredField,
            typeof(StaticAudioSource), false },
        new object[] { typeof(Atmosphere), Atmosphere_TakeAtmospherePortion_Patch.MixVolumeField,
            typeof(VolumeLitres), false },
        new object[] { typeof(Atmosphere), Atmosphere_TakeAtmospherePortion_Patch.MixGasField,
            typeof(GasMixture), false },
    };

    /// The submerged-radiator patch writes these through their private setters (by nameof, so only
    /// the setters can go missing). Check them through reflection without initializing Harmony's
    /// AccessTools.
    [Theory]
    [InlineData(nameof(RadiatorRotatable.SolarVisibility))]
    [InlineData(nameof(RadiatorRotatable.HeatingEfficiency))]
    public void RadiatorSetterExists(string property)
    {
        var info = typeof(RadiatorRotatable)
            .GetProperty(property, BindingFlags.Public | BindingFlags.Instance);
        Assert.True(info != null, $"RadiatorRotatable.{property} is gone");
        Assert.Equal(typeof(float), info.PropertyType);
        Assert.True(info.GetSetMethod(true) != null, $"RadiatorRotatable.{property} has no setter");
    }

    /// No string literal naming a field is left in the mod's reflection calls: they all go through
    /// the constants above.
    [Fact]
    public void ModLooksFieldsUpOnlyThroughCheckedNames()
    {
        var literal = new System.Text.RegularExpressions.Regex(
            @"(GetField|AccessTools\.Field|FieldRefAccess<[^>]*>|AccessTools\.Property|" +
            @"GetProperty|AccessTools\.Method|GetMethod)\(\s*(typeof\([^)]*\),\s*)?""");
        var src = Repository.Source;
        var hits = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => Path.GetRelativePath(src, f)
                .Split(Path.DirectorySeparatorChar)[0] is not ("bin" or "obj"))
            .SelectMany(f => File.ReadAllLines(f)
                .Select((line, i) => (file: f, line: i + 1, text: line)))
            .Where(l => literal.IsMatch(l.text))
            .Select(l => $"{Path.GetRelativePath(src, l.file)}:{l.line}: {l.text.Trim()}")
            .ToList();
        Assert.Empty(hits);
    }

    /// The storm-chain fix on clients restarts the event through this private setter.
    [Fact]
    public void WeatherRunningSetterExists()
    {
        var setter = WeatherManager_DeserialiseDeltaState_Patch.RunningSetter;
        Assert.True(setter != null, "WeatherManager.IsWeatherEventRunning has no setter");
        Assert.True(setter.IsStatic, "WeatherManager.IsWeatherEventRunning is no longer static");
    }

    [Theory]
    [MemberData(nameof(FieldsByName))]
    public void FieldReadByNameExists(Type type, string name, Type fieldType, bool isStatic)
    {
        var field = FindField(type, name);
        Assert.True(field != null, $"{type.Name}.{name} is gone");
        Assert.Equal(fieldType, field.FieldType);
        Assert.Equal(isStatic, field.IsStatic);
    }
}
