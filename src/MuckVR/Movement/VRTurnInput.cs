using UnityEngine;

namespace MuckVR
{
    internal enum VRTurnMode { Snap, Smooth, Off }

    internal struct VRTurnInput
    {
        private const float StickThreshold = .7f;
        private enum Gesture { NeedsNeutral, Ready, SmoothTurn, Consumed }
        private Gesture gesture;

        internal float Read(Vector2 stick, VRTurnMode mode, float deadzone, int snapAngle, int smoothSpeed,
            bool invert, float deltaTime, out int buildRotation)
        {
            buildRotation = 0;
            if (stick.sqrMagnitude <= deadzone * deadzone)
            {
                gesture = Gesture.Ready;
                return 0f;
            }
            if (gesture == Gesture.NeedsNeutral || gesture == Gesture.Consumed)
                return 0f;

            float horizontal = Mathf.Abs(stick.x);
            float vertical = Mathf.Abs(stick.y);
            float direction = invert ? -Mathf.Sign(stick.x) : Mathf.Sign(stick.x);
            if (gesture == Gesture.Ready)
            {
                if (vertical > StickThreshold && vertical > horizontal)
                {
                    gesture = Gesture.Consumed;
                    buildRotation = stick.y > 0f ? -1 : 1;
                    return 0f;
                }
                if (horizontal <= vertical)
                    return 0f;
                if (mode == VRTurnMode.Snap && horizontal > StickThreshold)
                {
                    gesture = Gesture.Consumed;
                    return direction * snapAngle;
                }
                if (mode != VRTurnMode.Smooth || horizontal <= deadzone)
                    return 0f;
                gesture = Gesture.SmoothTurn;
            }

            // Keep horizontal and build-rotation gestures separate until the stick centers.
            // Limit a single update so a missed frame can't become an abrupt turn.
            return horizontal > vertical
                ? direction * smoothSpeed * Mathf.InverseLerp(deadzone, 1f, horizontal) * Mathf.Clamp(deltaTime, 0f, .05f)
                : 0f;
        }
    }
}
