using Assets.Scripts;
using Assets.Scripts.Atmospherics;
using Assets.Scripts.GridSystem;
using Assets.Scripts.Objects.Items;
using Assets.Scripts.Inventory;
using Assets.Scripts.Objects.Entities;
using HarmonyLib;
using JetBrains.Annotations;
using UnityEngine;

namespace TitanVT
{
    /// The game has no swimming: buoyancy skips entities, so a player in the methane sea sinks and walks the
    /// seabed, and off the ground they have no control at all. This is a small assist so nobody gets stuck in a
    /// basin: while the body is below the surface, holding ascend swims slowly upward, movement keys paddle
    /// sideways when off the ground, and sinking is slowed. It lifts the body only to the surface, where the
    /// head stays above it, so it gets you to shore but does not make the sea a place to fly around in.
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

        static readonly AccessTools.FieldRef<MovementController, bool> IsGroundRef = Bool("IsGround");
        static readonly AccessTools.FieldRef<MovementController, bool> NearGroundRef = Bool("NearGround");

        static AccessTools.FieldRef<MovementController, bool> Bool(string property)
        {
            try
            {
                return AccessTools.FieldRefAccess<MovementController, bool>($"<{property}>k__BackingField");
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[TitanVT] swim assist: no {property} on MovementController ({e.Message})");
                return null;
            }
        }

        public static void Postfix(MovementController __instance)
        {
            if (!SeaAtmosphere.Enabled || GameManager.IsBatchMode || GameManager.GameState != GameState.Running)
                return;
            var human = __instance.parentEntity;
            var body = __instance.controllingBody;
            if (human == null || body == null || body.isKinematic) return;
            if (human.State != EntityState.Alive || human.Room != null) return;
            if (__instance.ControlMode != MovementController.Mode.Animation) return;
            // Waist deep or more: below that the player can simply walk.
            if (SeaLevel.Depth(human.CenterPosition) <= 0f) return;

            bool input = InventoryManager.AllowMouseControl && InventoryManager.EnablePlayerKeys && !Cursor.visible;
            bool grounded = (IsGroundRef != null && IsGroundRef(__instance)) || (NearGroundRef != null && NearGroundRef(__instance));
            var velocity = body.velocity;
            var accel = Vector3.zero;

            // Up: hold ascend to rise against gravity; otherwise the liquid slows the fall.
            if (input && KeyManager.GetAscend() > 0.01f)
                accel.y = -Physics.gravity.y + (RiseSpeed - velocity.y) * Response;
            else if (velocity.y < -MaxSinkSpeed)
                accel.y = (-MaxSinkSpeed - velocity.y) * Response;
            accel.y = Mathf.Clamp(accel.y, 0f, MaxAcceleration - Physics.gravity.y);

            // Sideways: on the seabed the game's own walking works, so paddle only when off the ground.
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

    /// The gas jetpack's propellant check subtracts the outside atmosphere's total moles, scaled to the
    /// canister's volume, as back-pressure. Total moles include liquids, and a sea cell holds ~170,000 mol of
    /// liquid methane, so underwater every canister reads as empty. Liquids add no pressure in the game's
    /// chemistry (the low/critical warnings already use pressure), so on Titan count only the outside gas.
    /// The electric jetpack overrides HasPropellent and is not affected.
    [HarmonyPatch(typeof(Jetpack), nameof(Jetpack.HasPropellent), MethodType.Getter)]
    [UsedImplicitly]
    public static class Jetpack_HasPropellent_Patch
    {
        public static bool Prefix(Jetpack __instance, ref bool __result)
        {
            if (!SeaAtmosphere.Enabled) return true;
            var outside = __instance.WorldAtmosphere;
            if (outside == null || outside.TotalMolesLiquids <= MoleQuantity.Zero) return true;
            if (__instance.PropellentSlot == null || !__instance.PropellentSlot.Contains<GasCanister>(out var canister)
                || canister.InternalAtmosphere == null)
            {
                __result = false;
                return false;
            }
            var inside = canister.InternalAtmosphere;
            var backPressure = new MoleQuantity(outside.TotalMolesGases.ToDouble() * inside.Volume.ToDouble() / outside.Volume.ToDouble());
            __result = inside.GasMixture.GetTotalMolesGassesAndLiquids - backPressure >= __instance.MolesToUse * __instance.OutputSetting;
            return false;
        }
    }
}
