using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MuckVR
{
    internal static class VRMeleeFeedback
    {
        private const int MaxPendingImpacts = 128;
        private const float ConfirmationLifetime = 4f;
        private static readonly MethodInfo SpawnParticles =
            typeof(Hitable).GetMethod("SpawnParticles", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly List<PendingImpact> pending = new List<PendingImpact>();
        private static readonly Dictionary<GameObject, AudioLayer[]> cueLayers = new Dictionary<GameObject, AudioLayer[]>();
        private static readonly Dictionary<GameObject, GameObject> mutedPrefabs = new Dictionary<GameObject, GameObject>();
        private static readonly System.Random variation = new System.Random();
        private static GameObject mutedRoot;
        private static Hitable mutedTarget;

        private struct PendingImpact
        {
            internal Hitable Target;
            internal Vector3 Point;
            internal float Expires;
        }

        private struct AudioLayer
        {
            internal AudioSource Source;
            internal AudioClip[] Normal, Critical;
            internal float MinPitch, MaxPitch;

            internal AudioClip[] Clips(bool critical) => critical && Critical.Length > 0 ? Critical : Normal;
        }

        internal struct Frame
        {
            private bool hasImpact;
            private float strongest, audioStrength;
            private AudioLayer[] audio;
            private Vector3 point;
            private bool critical;

            internal bool Add(Hitable target, Vector3 position, int damage, float nominalDamage, HitEffect effect)
            {
                float strength = Strength(damage, nominalDamage);
                hasImpact = true;
                strongest = Mathf.Max(strongest, strength);

                AudioLayer[] layers = ReadLayers(target.hitFx);
                bool usesCriticalClip = effect != HitEffect.Normal;
                if (layers == null || !CanPlay(layers, usesCriticalClip))
                    return false;

                // Use one sound and one pulse per sampled frame. Every contact
                // still resolves immediately, including the rest of a sweep.
                if (audio == null || strength > audioStrength)
                {
                    audio = layers;
                    audioStrength = strength;
                    point = position;
                    critical = usesCriticalClip;
                }
                if (damage > 0)
                    RememberImpact(target, position);
                return true;
            }

            internal void Play(bool left)
            {
                if (!hasImpact)
                    return;
                int maximum = MuckVRPlugin.MeleeImpactPulse.Value;
                if (maximum > 0)
                    VRInputManager.Instance?.TriggerHapticPulse(left, Pulse(strongest, maximum));
                if (audio != null)
                    PlayAudio(audio, point, audioStrength, critical);
            }
        }

        internal static float Strength(int damage, float nominalDamage) =>
            Mathf.Clamp01(damage / Mathf.Max(1f, nominalDamage));

        internal static ushort Pulse(float strength, int maximum) =>
            (ushort)Mathf.RoundToInt(maximum * Mathf.Lerp(.18f, 1f, strength));

        private static void RememberImpact(Hitable target, Vector3 point)
        {
            PrunePending();
            if (pending.Count == MaxPendingImpacts)
                pending.RemoveAt(0);
            pending.Add(new PendingImpact
            {
                Target = target,
                Point = point,
                Expires = Time.unscaledTime + ConfirmationLifetime
            });
        }

        private static void PrunePending()
        {
            float now = Time.unscaledTime;
            for (int i = pending.Count - 1; i >= 0; i--)
                if (pending[i].Expires <= now || pending[i].Target == null)
                    pending.RemoveAt(i);
        }

        internal static Hitable EnterDamage(Hitable target, int fromClient, Vector3 point)
        {
            Hitable previous = mutedTarget;
            mutedTarget = null;
            if (LocalClient.instance == null || fromClient != LocalClient.instance.myId)
                return previous;

            PrunePending();
            for (int i = 0; i < pending.Count; i++)
            {
                PendingImpact impact = pending[i];
                // Muck forwards the contact position unchanged in the reliable
                // response. Match the actual object and all three float values.
                if (impact.Target != target || !impact.Point.Equals(point))
                    continue;
                pending.RemoveAt(i);
                mutedTarget = target;
                break;
            }
            return previous;
        }

        internal static void LeaveDamage(Hitable previous) => mutedTarget = previous;

        internal static GameObject UseMutedPrefab(Hitable target)
        {
            GameObject original = target.hitFx;
            if (target != mutedTarget || original == null)
                return null;

            if (!mutedPrefabs.TryGetValue(original, out GameObject quiet) || quiet == null)
            {
                if (mutedRoot == null)
                {
                    mutedRoot = new GameObject("MuckVR Muted Impact Templates");
                    mutedRoot.SetActive(false);
                }
                // An inactive parent keeps play-on-awake sources silent while
                // making the template. The native spawn copies its mute flags.
                quiet = Object.Instantiate(original, mutedRoot.transform, false);
                foreach (AudioSource source in quiet.GetComponentsInChildren<AudioSource>(true))
                    source.mute = true;
                mutedPrefabs[original] = quiet;
            }
            target.hitFx = quiet;
            return original;
        }

        internal static void SpawnLightImpact(Hitable target, Vector3 point, Vector3 outward, bool mute)
        {
            if (target.hitFx == null)
                return;
            Hitable previous = mutedTarget;
            try
            {
                mutedTarget = mute ? target : null;
                SpawnParticles?.Invoke(target, new object[] { point, outward, (int)HitEffect.Normal });
            }
            finally
            {
                mutedTarget = previous;
            }
        }

        private static AudioLayer[] ReadLayers(GameObject fx)
        {
            if (fx == null)
                return null;
            if (cueLayers.TryGetValue(fx, out AudioLayer[] cached))
                return cached;

            var layers = new List<AudioLayer>();
            HitParticles[] effects = fx.GetComponentsInChildren<HitParticles>(true);
            foreach (RandomSfx random in fx.GetComponentsInChildren<RandomSfx>(true))
            {
                AudioSource source = random.GetComponent<AudioSource>();
                if (source == null || !source.enabled || source.mute)
                    continue;
                HitParticles drivenBy = Array.Find(effects, particles => particles.audio == random);
                if (!random.playOnAwake && drivenBy == null)
                    continue;
                layers.Add(new AudioLayer
                {
                    Source = source,
                    Normal = ValidClips(random.sounds),
                    Critical = ValidClips(drivenBy != null ? drivenBy.critHit : null),
                    MinPitch = Mathf.Min(random.minPitch, random.maxPitch),
                    MaxPitch = Mathf.Max(random.minPitch, random.maxPitch)
                });
            }
            return cueLayers[fx] = layers.ToArray();
        }

        private static AudioClip[] ValidClips(AudioClip[] clips) =>
            clips == null ? Array.Empty<AudioClip>() : Array.FindAll(clips, clip => clip != null);

        private static bool CanPlay(AudioLayer[] layers, bool critical)
        {
            foreach (AudioLayer layer in layers)
                if (layer.Source != null && layer.Clips(critical).Length > 0)
                    return true;
            return false;
        }

        private static void PlayAudio(AudioLayer[] layers, Vector3 point, float strength, bool critical)
        {
            var emitter = new GameObject("MuckVR Melee Impact");
            emitter.transform.position = point;
            float gain = Mathf.Lerp(.32f, 1f, Mathf.Sqrt(strength));
            float pitchFactor = Mathf.Lerp(1.14f, 1f, strength);
            float lifetime = 0f;
            foreach (AudioLayer layer in layers)
            {
                AudioClip[] clips = layer.Clips(critical);
                AudioSource original = layer.Source;
                if (original == null || clips.Length == 0)
                    continue;
                var source = emitter.AddComponent<AudioSource>();
                source.playOnAwake = false;
                source.clip = clips[variation.Next(clips.Length)];
                source.volume = original.volume * gain;
                source.pitch = Mathf.Clamp(Mathf.Lerp(layer.MinPitch, layer.MaxPitch, (float)variation.NextDouble()) * pitchFactor, .1f, 3f);
                source.spatialBlend = original.spatialBlend;
                source.spatialize = original.spatialize;
                source.outputAudioMixerGroup = original.outputAudioMixerGroup;
                source.rolloffMode = original.rolloffMode;
                source.minDistance = original.minDistance;
                source.maxDistance = original.maxDistance;
                source.priority = original.priority;
                source.spread = original.spread;
                source.dopplerLevel = original.dopplerLevel;
                if (original.rolloffMode == AudioRolloffMode.Custom)
                    source.SetCustomCurve(AudioSourceCurveType.CustomRolloff, original.GetCustomCurve(AudioSourceCurveType.CustomRolloff));
                source.Play();
                lifetime = Mathf.Max(lifetime, source.clip.length / source.pitch);
            }
            Object.Destroy(emitter, lifetime);
        }

        internal static void Reset()
        {
            pending.Clear();
            cueLayers.Clear();
            mutedPrefabs.Clear();
            mutedTarget = null;
            if (mutedRoot != null)
                Object.Destroy(mutedRoot);
            mutedRoot = null;
        }
    }
}
