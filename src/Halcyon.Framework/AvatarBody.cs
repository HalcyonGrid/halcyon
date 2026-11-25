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

        /// <summary>The mass of the default appearance, which an avatar has until its first appearance message.</summary>
        public static float DefaultMass
        {
            get { return Mass(AvatarAppearance.GetDefaultVisualParams()); }
        }
    }
}
