using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Assets.Scripts;
using Assets.Scripts.Atmospherics;
using Assets.Scripts.GridSystem;
using Assets.Scripts.Inventory;
using Assets.Scripts.Objects;
using Assets.Scripts.Objects.Entities;
using Assets.Scripts.Objects.Items;
using HarmonyLib;
using JetBrains.Annotations;
using TitanVT.Sea.Simulation;
using TitanVT.Shared;
using UnityEngine;

namespace TitanVT.Sea.Patches
{
    /// The game has no swimming: buoyancy skips entities, so a player in the methane sea sinks and
    /// walks the seabed, and off the ground they have no control at all. This is a small assist so
    /// nobody gets stuck in a basin: while the body is below the surface, holding ascend swims
    /// slowly upward, movement keys paddle sideways when off the ground, and sinking is slowed. It
    /// lifts the body only to the surface, where the head stays above it, so it gets you to shore
    /// but does not make the sea a place to fly around in.
    [HarmonyPatch(typeof(MovementController), nameof(MovementController.PhysicsUpdate))]
    [UsedImplicitly]
    public static class MovementController_PhysicsUpdate_SwimPatch
    {
        /// Upward swim speed while holding ascend (m/s).
        const float RiseSpeed = 1.2f;
        /// Paddling speed off the ground (m/s).
        const float PaddleSpeed = 1.4f;
        /// Fastest sinking speed in the liquid (m/s).
        const float MaxSinkSpeed = 2f;
        /// How quickly the velocity is pulled towards those targets (1/s).
        const float Response = 4f;
        /// Upper limit on the assist's acceleration (m/s²), so it stays weak.
        const float MaxAcceleration = 6f;

        /// Backing fields of MovementController's IsGround and NearGround, read by name (checked by
        /// Tests/TitanVT.GameTests).
        internal const string IsGroundField = "<IsGround>k__BackingField",
            NearGroundField = "<NearGround>k__BackingField";
        static readonly AccessTools.FieldRef<MovementController, bool> IsGroundRef =
            Bool(IsGroundField);
        static readonly AccessTools.FieldRef<MovementController, bool> NearGroundRef = Bool(
            NearGroundField);

        static AccessTools.FieldRef<MovementController, bool> Bool(string field)
        {
            try
            {
                return AccessTools.FieldRefAccess<MovementController, bool>(field);
            }
            catch (System.Exception e)
            {
                ModLog.Warning($"swim assist: no {field} on MovementController ({e.Message})");
                return null;
            }
        }

        public static void Postfix(MovementController __instance)
        {
            if (!SeaAtmosphere.Enabled || GameManager.IsBatchMode
                || GameManager.GameState != GameState.Running)
                return;
            var human = __instance.parentEntity;
            var body = __instance.controllingBody;
            if (human == null || body == null || body.isKinematic) return;
            if (human.State != EntityState.Alive || human.Room != null) return;
            if (__instance.ControlMode != MovementController.Mode.Animation) return;
            // Waist deep or more: below that the player can simply walk.
            if (SeaLevel.Depth(human.CenterPosition) <= 0f) return;

            bool input = InventoryManager.AllowMouseControl && InventoryManager.EnablePlayerKeys
                && !Cursor.visible;
            bool grounded = (IsGroundRef != null && IsGroundRef(__instance))
                || (NearGroundRef != null && NearGroundRef(__instance));
            var velocity = body.velocity;
            var accel = Vector3.zero;

            // Up: hold ascend to rise against gravity; otherwise the liquid slows the fall.
            if (input && KeyManager.GetAscend() > 0.01f)
                accel.y = -Physics.gravity.y + (RiseSpeed - velocity.y) * Response;
            else if (velocity.y < -MaxSinkSpeed)
                accel.y = (-MaxSinkSpeed - velocity.y) * Response;
            accel.y = Mathf.Clamp(accel.y, 0f, MaxAcceleration - Physics.gravity.y);

            // Sideways: on the seabed the game's own walking works, so paddle only when off the
            // ground.
            if (input && !grounded)
            {
                var wish = human.CharacterRotationY.TransformDirection(
                    new Vector3(KeyManager.GetRightAxis(), 0f, KeyManager.GetForwardAxis()));
                wish.y = 0f;
                wish = Vector3.ClampMagnitude(wish, 1f) * PaddleSpeed;
                var flat = new Vector3(velocity.x, 0f, velocity.z);
                accel += Vector3.ClampMagnitude((wish - flat) * Response, MaxAcceleration);
            }

            if (accel != Vector3.zero)
                body.AddForce(accel, ForceMode.Acceleration);
        }
    }

    /// Walking in the sea is slower: the suit's speed multiplier is capped at WadeSpeed once the
    /// liquid is chest deep, so every suit walks the seabed at the hazard suit's 0.6 at most (the
    /// hazard suit is not slowed further). The cap eases in from the feet so stepping off the shore
    /// is not a sudden brake.
    [HarmonyPatch(typeof(MovementController), MovementHandler)]
    [UsedImplicitly]
    public static class MovementController_MovementHandler_WadePatch
    {
        /// The private method that walks the player, read by name (checked by
        /// Tests/TitanVT.GameTests).
        internal const string MovementHandler = "MovementHandler";
        /// The suit getter whose result the walk speed is multiplied by.
        internal const string SpeedGetter = "get_MovementSpeedMultiplier";
        /// Fastest speed multiplier when chest deep.
        const float WadeSpeed = 0.6f;
        /// Depth of the feet below the surface (m) at which the cap is fully on.
        const float FullDepth = 1.2f;

        public static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions)
        {
            var cap = AccessTools.Method(typeof(MovementController_MovementHandler_WadePatch),
                nameof(Cap));
            bool afterGetter = false, done = false;
            foreach (var code in instructions)
            {
                yield return code;
                if (done) continue;
                if (code.operand is MethodInfo m && m.Name == SpeedGetter)
                    afterGetter = true;
                // `Suit?.MovementSpeedMultiplier ?? 1f` goes through a float? temporary and ends in
                // one float store: cap the value stored there.
                else if (afterGetter && code.IsStloc() && code.operand is LocalBuilder local
                    && local.LocalType == typeof(float))
                {
                    yield return LoadFrom(code);
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return new CodeInstruction(OpCodes.Call, cap);
                    yield return new CodeInstruction(code.opcode, code.operand);
                    done = true;
                }
            }
            if (!done)
                ModLog.Warning(
                    "wading: suit speed not found in MovementController.MovementHandler, " +
                    "no underwater slowdown");
        }

        static CodeInstruction LoadFrom(CodeInstruction store) =>
            new CodeInstruction(store.opcode == OpCodes.Stloc_S ? OpCodes.Ldloc_S : OpCodes.Ldloc,
                store.operand);

        public static float Cap(float suitMultiplier, MovementController controller)
        {
            if (!SeaAtmosphere.Enabled) return suitMultiplier;
            var human = controller.parentEntity;
            if (human == null || human.Room != null) return suitMultiplier;
            float depth = SeaLevel.Depth(human.Position);
            if (depth <= 0f) return suitMultiplier;
            float cap = Mathf.Lerp(1f, WadeSpeed, depth / FullDepth);
            return Mathf.Min(suitMultiplier, cap);
        }
    }

    /// The game's item buoyancy is tuned for puddles: in the deep sea it pushes at its 15 m/s² cap
    /// the whole way up, so in Titan's gravity items left the surface at ~13 m/s and flew ~60 m.
    /// Extra drag under the sea holds the rise near MaxRise, a hop of under 10 m out of the
    /// surface; the game still decides where items float.
    [HarmonyPatch(typeof(DynamicThing), nameof(DynamicThing.PhysicsUpdate))]
    [UsedImplicitly]
    public static class DynamicThing_PhysicsUpdate_SeaDragPatch
    {
        /// Rise speed the drag holds items near (m/s); 4 settles at ~4.4, a ~7 m hop at 1.35 m/s²
        /// gravity.
        const float MaxRise = 4f;
        /// Drag on rise speed above MaxRise (1/s); has to beat the game's 15 m/s² push.
        const float Drag = 30f;

        public static void Postfix(DynamicThing __instance)
        {
            var body = __instance.RigidBody;
            if (!SeaAtmosphere.Enabled || __instance.IsEntity || body == null || body.isKinematic)
                return;
            float excess = body.velocity.y - MaxRise;
            if (excess > 0f && GlobalAtmosphereLiquid.IsUnderGlobalLiquid(__instance.Position))
                body.AddForce(Vector3.down * (excess * Drag), ForceMode.Acceleration);
        }
    }
}
