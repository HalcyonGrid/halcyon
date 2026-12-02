using System;
using System.Collections.Generic;

namespace Halcyon.Framework
{
    /// <summary>
    /// What an avatar's body is, in numbers, from the sliders of its appearance (ADR physics/0007, items 7 and 8): its height without shoes, its mass, its hip height and
    /// the walk, jump and step the hip height gives. Everything here is a function of the appearance message's visual parameters alone: nothing is stored, and the
    /// stored <c>avatar_height</c> number is never read, so two avatars of the same sliders are the same body and a shape changed in a session changes it at once.
    /// </summary>
    public static class AvatarBody
    {
        /// <summary>One visual parameter this record reads: its position in the appearance message's array and its id in <c>avatar_lad.xml</c>.</summary>
        public readonly struct Parameter
        {
            public readonly int Position;
            public readonly int Id;
            public readonly string Name;

            public Parameter(int position, int id, string name)
            {
                Position = position;
                Id = id;
                Name = name;
            }
        }

        /// <summary>The positions, as constants for the formulas below (and <see cref="AvatarAppearance.SetHeight"/>, which reads the same ones).</summary>
        public const int BodyHeight = 25, BodyThickness = 26, Male = 31, HeelHeight = 77, PlatformHeight = 78, BodyFat = 101, TorsoMusclesFemale = 105, LegMuscles = 107,
            TorsoMusclesMale = 119, HeadSize = 120, LegLength = 125, NeckLength = 148;

        /// <summary>
        /// The message carries the visual parameters of groups 0 and 3 of <c>avatar_lad.xml</c> in the order of their (distinct) ids, one byte each, p = b / 255 running from the
        /// parameter's minimum to its maximum. These are the ones the mass and the gait read. A test rebuilds this table from the file and fails when it differs.
        /// </summary>
        public static readonly IReadOnlyList<Parameter> Parameters = new[]
        {
            new Parameter(BodyHeight, 33, "Height"),
            new Parameter(BodyThickness, 34, "Thickness"),
            new Parameter(Male, 80, "male"),
            new Parameter(HeelHeight, 198, "Heel Height"),
            new Parameter(PlatformHeight, 503, "Platform Height"),
            new Parameter(BodyFat, 637, "Body Fat"),
            new Parameter(TorsoMusclesFemale, 649, "Torso Muscles"),
            new Parameter(LegMuscles, 652, "Leg Muscles"),
            new Parameter(TorsoMusclesMale, 678, "Torso Muscles"),
            new Parameter(HeadSize, 682, "Head Size"),
            new Parameter(LegLength, 692, "Leg Length"),
            new Parameter(NeckLength, 756, "Neck Length"),
        };

        /// <summary>How many bytes of the message the formulas need.</summary>
        public const int MinimumParameterCount = NeckLength + 1;

        /// <summary>The body mass index of the middle of the World Health Organisation's normal range (18.5 to 24.9), and the weights of the three groups of sliders (unsourced choices, ADR physics/0007 item 7).</summary>
        private const float MIDDLE_BMI = 22f, BODY_FAT_WEIGHT = 12f, THICKNESS_WEIGHT = 5f, MUSCLE_WEIGHT = 3f, MIN_BMI = 15f, MAX_BMI = 40f;

        /// <summary>A slider's position from 0 (its minimum) to 1 (its maximum). A message too short to have the parameter gives the default's.</summary>
        public static float Slider(byte[] visualParams, int position)
        {
            byte b = visualParams != null && position < visualParams.Length ? visualParams[position] : AvatarAppearance.VISUALPARAM_DEFAULT;
            return b / 255f;
        }

        /// <summary>The height without shoes, in metres: <c>AvatarAppearance.SetHeight</c>'s sum less its two shoe terms (1.231 to 2.280 m).</summary>
        public static float HeightWithoutShoes(byte[] visualParams)
        {
            return 1.23077f
                 + 0.516945f * Slider(visualParams, BodyHeight)
                 + 0.072514f * Slider(visualParams, HeadSize)
                 + 0.3836f * Slider(visualParams, LegLength)
                 + 0.076f * Slider(visualParams, NeckLength);
        }

        /// <summary>The body mass index: 22 at the middle sliders, moved most by body fat, then thickness, then muscle, held to 15 to 40.</summary>
        public static float BodyMassIndex(byte[] visualParams)
        {
            float torsoMuscles = Slider(visualParams, Slider(visualParams, Male) >= 0.5f ? TorsoMusclesMale : TorsoMusclesFemale);
            float muscle = (Slider(visualParams, LegMuscles) + torsoMuscles) / 2f;
            float bmi = MIDDLE_BMI
                      + BODY_FAT_WEIGHT * (Slider(visualParams, BodyFat) - 0.5f)
                      + THICKNESS_WEIGHT * (Slider(visualParams, BodyThickness) - 0.5f)
                      + MUSCLE_WEIGHT * (muscle - 0.5f);
            return Math.Min(Math.Max(bmi, MIN_BMI), MAX_BMI);
        }

        /// <summary>The body mass index's own definition: the mass of a body of the given height and index, in kilograms.</summary>
        public static float MassOf(float heightMetres, float bodyMassIndex)
        {
            return bodyMassIndex * heightMetres * heightMetres;
        }

        /// <summary>The avatar's mass in kilograms: the index times the height squared. Attachments add nothing.</summary>
        public static float Mass(byte[] visualParams)
        {
            return MassOf(HeightWithoutShoes(visualParams), BodyMassIndex(visualParams));
        }

        // ---- gait (ADR physics/0007 item 8) ----

        /// <summary>
        /// The leg bones of the viewer's skeleton (<c>avatar_skeleton.xml</c>: the knee 0.491 m under the hip, the ankle 0.468 m under the knee, the sole 0.061 m under the ankle) and how the
        /// two parameters that scale them lengthen them (<c>avatar_lad.xml</c>: id 33 Height 0.1 of the thigh and shin per unit over -2.3 to 2, id 692 Leg Length 0.2 per unit over -1 to 1).
        /// A test rebuilds the hip height from both files.
        /// </summary>
        private const float THIGH = 0.491f, SHIN = 0.468f, SOLE = 0.061f;

        /// <summary>The hip joint's height above the sole, in metres (L): 0.61 to 1.40, 1.006 at the middle sliders. It is 0.6076 + 0.4124 p25 + 0.3836 p125.</summary>
        public static float HipHeight(byte[] visualParams)
        {
            float height = -2.3f + 4.3f * Slider(visualParams, BodyHeight);
            float legs = -1f + 2f * Slider(visualParams, LegLength);
            return SOLE + (THIGH + SHIN) * (1f + 0.1f * height + 0.2f * legs);
        }

        /// <summary>The walking speed by the Froude relation, v = sqrt(0.25 g L) (Donelan and Kram 1997), in metres a second: 1.57 at the middle sliders.</summary>
        public static float WalkSpeed(float hipHeight, float gravity)
        {
            return (float)Math.Sqrt(0.25f * Math.Abs(gravity) * hipHeight);
        }

        /// <summary>Running is twice the walk: a Froude number of 1.0, above the walk-to-run transition at 0.5.</summary>
        public static float RunSpeed(float hipHeight, float gravity)
        {
            return 2f * WalkSpeed(hipHeight, gravity);
        }

        /// <summary>Flying keeps the speed it has had (0.03 x 128 x 4 m/s), no longer tied to the walk.</summary>
        public const float FlySpeed = 0.03f * 128f * 4f;

        /// <summary>The take-off speed of a jump of half the hip height, sqrt(2 g x 0.5 L): 3.14 m/s and 0.50 m at the middle sliders.</summary>
        public static float JumpSpeed(float hipHeight, float gravity)
        {
            return (float)Math.Sqrt(2f * Math.Abs(gravity) * 0.5f * hipHeight);
        }

        /// <summary>The highest step the avatar walks up, a third of the hip height: 0.33 m at the middle sliders.</summary>
        public static float StepUp(float hipHeight)
        {
            return 0.33f * hipHeight;
        }

        // ---- the climb (ADR physics/0009) ----

        /// <summary>The climb's reach is 1.2 times the hip height (a tunable guess, tuned on the owner's card): between the skeleton's waist and chest, the jump's 0.5 L and the arms' 0.7 L.</summary>
        public const float ClimbReachFactor = 1.2f;

        /// <summary>The most a climb reaches, 1.7 m: 1.2 times the largest hip height the sliders give (1.404 m), rounded up. It binds for no slider shape; it is a guard, and bounds the lengths the probe uses.</summary>
        public const float ClimbReachCap = 1.7f;

        /// <summary>The steepest slope the controller walks, which the rounded foot climbs a sharp edge on (<c>JoltCharacter.MAX_WALKABLE_SLOPE</c>), degrees.</summary>
        private const float FOOT_SLOPE_DEGREES = 65f;

        /// <summary>
        /// The least height of a top, above the feet, that the avatar climbs: above the highest sharp edge it walks up by itself, which is the step-up (<see cref="StepUp"/>) plus what its rounded
        /// foot climbs of an edge, r (1 - cos 65 degrees), 0.115 m for the radius of 0.2 m (the measured walk limits of check 56: 0.30, 0.45 and 0.60 m at L 0.61, 1.006 and 1.4). At or below it
        /// the avatar walks up and the jump key is a jump.
        /// </summary>
        public static float ClimbMinimum(float hipHeight, float radius)
        {
            return StepUp(hipHeight) + radius * (1f - (float)Math.Cos(FOOT_SLOPE_DEGREES * Math.PI / 180.0));
        }

        /// <summary>The highest top, above the feet, that the avatar climbs: min(1.2 L, 1.7 m): 0.73, 1.10, 1.21 and 1.68 m for the four shapes of ADR physics/0009's table.</summary>
        public static float ClimbReach(float hipHeight)
        {
            return Math.Min(ClimbReachFactor * hipHeight, ClimbReachCap);
        }

        /// <summary>How fast the climb goes, up and then over: the avatar's walk (a tunable guess: a climb takes a time that scales with sqrt(L / g), as a stride does).</summary>
        public static float ClimbSpeed(float hipHeight, float gravity)
        {
            return WalkSpeed(hipHeight, gravity);
        }

        /// <summary>The mass of the default appearance, which an avatar has until its first appearance message.</summary>
        public static float DefaultMass
        {
            get { return Mass(AvatarAppearance.GetDefaultVisualParams()); }
        }
    }
}
