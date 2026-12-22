using RimWorld;
using Verse;

namespace MindExpansion.ASFR
{
    /// <summary>
    /// Throwing verb of the petrifying grenade weapon.
    /// Per Mr.G's explicit authorization in M34-Alpha-RC2-Fix, unified with vanilla RimWorld
    /// grenades (Weapon_GrenadeFrag / Weapon_GrenadeEMP / Weapon_GrenadeMolotov): reusable
    /// multi-throw weapon governed by RangedWeapon_Cooldown instead of one-use self-destruction.
    /// </summary>
    public class Verb_AsfrPetrifyingGrenade : Verb_LaunchProjectile
    {
        protected override bool TryCastShot()
        {
            return base.TryCastShot();
        }
    }
}
