using UnityEngine;

namespace MuckVR
{
    /// <summary>One recovering full-strength strike shared by the local player's weapons.</summary>
    internal sealed class VRMeleeRecovery
    {
        private float baseRecoverySeconds;
        private double recoveredSeconds;
        private float lastUpdateTime;
        private float lastPerkMultiplier;
        private double pendingDamage;
        private double pendingLifesteal;
        private double pendingJuice;

        internal bool IsRecovering => baseRecoverySeconds > 0f;

        internal static float BaseInterval(float clipSeconds, float weaponSpeed)
        {
            float seconds = clipSeconds / weaponSpeed;
            return clipSeconds > 0f && weaponSpeed > 0f &&
                seconds > 0f && !float.IsInfinity(seconds) ? seconds : 0f;
        }

        internal void Advance(float now, float perkMultiplier)
        {
            if (!IsRecovering)
                return;

            // A perk change sets the rate going forward. Expiry leaves earned recovery intact.
            recoveredSeconds += Mathf.Max(0f, now - lastUpdateTime) * (double)lastPerkMultiplier;
            if (recoveredSeconds >= baseRecoverySeconds)
                baseRecoverySeconds = 0f;
            lastUpdateTime = now;
            lastPerkMultiplier = perkMultiplier;
        }

        internal float Spend(float now, float nextBaseInterval, float perkMultiplier)
        {
            Advance(now, perkMultiplier);
            float charge = IsRecovering ? (float)(recoveredSeconds / baseRecoverySeconds) : 1f;
            baseRecoverySeconds = nextBaseInterval;
            recoveredSeconds = 0.0;
            lastUpdateTime = now;
            lastPerkMultiplier = perkMultiplier;
            return charge;
        }

        internal int AccrueLifesteal(int fullStrengthHeal, float charge)
        {
            pendingLifesteal += fullStrengthHeal * (double)charge;
            int heal = (int)pendingLifesteal;
            pendingLifesteal -= heal;
            return heal;
        }

        internal int ScaleDamage(int fullDamage, float charge)
        {
            // Muck transmits whole damage points. Carry the fractional part so
            // rounding cannot reward or erase a series of light contacts.
            pendingDamage += fullDamage * (double)charge;
            int damage = (int)pendingDamage;
            pendingDamage -= damage;
            return damage;
        }

        internal bool AccrueJuice(float charge)
        {
            pendingJuice += charge;
            if (pendingJuice < 1.0)
                return false;
            pendingJuice -= 1.0;
            return true;
        }

        internal void Reset()
        {
            baseRecoverySeconds = 0f;
            recoveredSeconds = 0.0;
            pendingDamage = 0.0;
            pendingLifesteal = 0.0;
            pendingJuice = 0.0;
        }
    }
}
