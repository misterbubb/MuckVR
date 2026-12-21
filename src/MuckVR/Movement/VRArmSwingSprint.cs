using UnityEngine;

namespace MuckVR
{
    internal struct VRArmSwingSprint
    {
        // Tracking-space metres and seconds. Score the pump in the up/down
        // and fore/aft plane so a small or seated arm swing can still run.
        private const float MinimumHandSpeed = .25f;
        private const float FullHandSpeed = .75f;
        private const float MaxSampleSpeed = 5f;
        private const float MaxSampleGap = .09f;
        private const float RiseTime = .065f;
        private const float ReleaseTime = .13f;
        private const float StartRatio = .40f;
        private const float StopRatio = .22f;
        private const float MinimumHandRatio = .14f;
        private const float BothHandsIdleLimit = .15f;

        private bool hasPose;
        private Vector3 lastForward, lastHead, lastLeft, lastRight;
        private bool sprinting;
        private float bothHandsIdle;

        internal float LeftRatio { get; private set; }
        internal float RightRatio { get; private set; }
        internal float Ratio => (LeftRatio + RightRatio) * .5f;

        internal bool Read(Vector3 forward, Vector3 head, Vector3 leftPosition, Vector3 rightPosition, float deltaTime)
        {
            bool continuous = hasPose && deltaTime > 0f && deltaTime <= MaxSampleGap;
            Vector3 leftFromHead = leftPosition - head;
            Vector3 rightFromHead = rightPosition - head;
            if (continuous)
            {
                Vector3 headDelta = head - lastHead;
                Vector3 leftDelta = leftFromHead - lastLeft + headDelta;
                Vector3 rightDelta = rightFromHead - lastRight + headDelta;
                float bodyUp = SharedTravel(headDelta.y, SharedTravel(leftDelta.y, rightDelta.y));
                float bodyForward = SharedTravel(Vector3.Dot(headDelta, forward),
                    SharedTravel(Vector3.Dot(leftDelta, forward), Vector3.Dot(rightDelta, forward)));
                Vector3 bodyDelta = forward * bodyForward + Vector3.up * bodyUp;
                float left = HandRatio(lastLeft, leftFromHead, leftDelta, bodyDelta, forward, deltaTime);
                float right = HandRatio(lastRight, rightFromHead, rightDelta, bodyDelta, forward, deltaTime);
                LeftRatio = Smooth(LeftRatio, left, deltaTime);
                RightRatio = Smooth(RightRatio, right, deltaTime);
                bothHandsIdle = left + right > 0f ? 0f : bothHandsIdle + deltaTime;
            }
            else
            {
                bothHandsIdle = 0f;
                LeftRatio = RightRatio = 0f;
            }

            lastForward = forward;
            lastHead = head;
            lastLeft = leftFromHead;
            lastRight = rightFromHead;
            hasPose = true;

            // Averaging carries the drive through each hand's reversal.
            // Both hands still need to contribute so a solo weapon swing
            // can't start or sustain a sprint.
            sprinting = bothHandsIdle < BothHandsIdleLimit && Ratio >= (sprinting ? StopRatio : StartRatio) &&
                Mathf.Min(LeftRatio, RightRatio) >= MinimumHandRatio;
            return sprinting;
        }

        private float HandRatio(Vector3 previous, Vector3 current, Vector3 trackedDelta, Vector3 bodyDelta,
            Vector3 forward, float deltaTime)
        {
            float maxTravel = MaxSampleSpeed * deltaTime;
            if (!(trackedDelta.sqrMagnitude <= maxTravel * maxTravel))
                return 0f;

            // Only subtract translation shared by the head and both hands.
            // An independent head bob should not erase one arm's pump.
            Vector3 independent = trackedDelta - bodyDelta;
            float yawTravel = Vector3.Dot(previous, forward - lastForward);
            float forwardTravel = Vector3.Dot(independent, forward);
            forwardTravel = SharedTravel(forwardTravel, forwardTravel + yawTravel);
            float verticalTravel = independent.y;
            float speed = Mathf.Sqrt(forwardTravel * forwardTravel + verticalTravel * verticalTravel) / deltaTime;
            return Mathf.InverseLerp(MinimumHandSpeed, FullHandSpeed, speed);
        }

        private static float Smooth(float current, float target, float deltaTime)
        {
            float time = target > current ? RiseTime : ReleaseTime;
            return Mathf.Lerp(current, target, 1f - Mathf.Exp(-deltaTime / time));
        }

        private static float SharedTravel(float first, float second) => first * second > 0f
            ? Mathf.Sign(first) * Mathf.Min(Mathf.Abs(first), Mathf.Abs(second)) : 0f;
    }
}
