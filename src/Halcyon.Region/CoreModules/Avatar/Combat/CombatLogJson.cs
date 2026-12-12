// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Avatar.Combat
{
    /// <summary>
    /// The combat log's lines as JSON (handoff brief 123 item B6 stage 5, ADR scripting/0010 point 11): a <c>DAMAGE</c> object and a <c>DEATH</c> object with exactly the documented fields, and the packing of lines into
    /// messages of at most <see cref="DamageRules.CombatLogMaxBytes"/> bytes. Pure: nothing here reads the region, so nothing here can leak what a listener may not see.
    /// <para>
    /// Each object has a <c>code</c> that says which it is. A position is an array of three numbers. Every key is a string in its dashed form. A script's name is cut to <see cref="MaxScriptNameUnits"/> units.
    /// </para>
    /// </summary>
    internal static class CombatLogJson
    {
        /// <summary>The longest script name a line carries.</summary>
        internal const int MaxScriptNameUnits = 63;

        /// <summary>Most recorded changes of one amount (<c>llAdjustDamage</c> calls) that a line is built from.</summary>
        internal const int MaxChanges = 32;

        private static readonly JsonWriterOptions s_options = new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Indented = false };

        /// <summary>
        /// A <c>DAMAGE</c> object: the amount applied, the amount the source asked, the type, the source, target, owner and rezzer, and what each script did to the amount. When the object does not fit in one message the
        /// last changes are left out until it does (the amount it says is the one applied whatever was left out).
        /// </summary>
        internal static string Damage(DamageEvent damage, float amount, IReadOnlyList<DamageBatch.Change> changes)
        {
            int count = Math.Min(changes?.Count ?? 0, MaxChanges);
            string json = DamageObject(damage, amount, changes, count);
            while (count > 0 && Encoding.UTF8.GetByteCount(json) > DamageRules.CombatLogMaxBytes - 2)
            {
                count--;
                json = DamageObject(damage, amount, changes, count);
            }
            return json;
        }

        private static string DamageObject(DamageEvent damage, float amount, IReadOnlyList<DamageBatch.Change> changes, int count)
        {
            ArrayBufferWriter<byte> buffer = new ArrayBufferWriter<byte>(512);
            using (Utf8JsonWriter writer = new Utf8JsonWriter(buffer, s_options))
            {
                DamageSourceInfo source = damage.SourceInfo;
                writer.WriteStartObject();
                writer.WriteString("code", "DAMAGE");
                writer.WriteNumber("damage", Finite(amount));
                writer.WriteNumber("initial", Finite(damage.OriginalAmount));
                writer.WriteNumber("type", damage.Type);
                writer.WriteString("source", Key(source?.Key ?? damage.SourcePart));
                writer.WriteString("target", Key(damage.Target));
                writer.WriteString("owner", Key(source?.Owner ?? damage.SourceOwner));
                writer.WriteString("rezzer", Key(source?.Rezzer ?? UUID.Zero));
                writer.WriteStartArray("modifications");

                // One entry for each prim that changed the amount, in the order they first did, each with its changes in order.
                List<UUID> tasks = new List<UUID>();
                for (int i = 0; i < count; i++)
                {
                    if (!tasks.Contains(changes[i].Task))
                        tasks.Add(changes[i].Task);
                }
                foreach (UUID task in tasks)
                {
                    writer.WriteStartObject();
                    writer.WriteString("task_id", Key(task));
                    writer.WriteStartArray("events");
                    for (int i = 0; i < count; i++)
                    {
                        if (changes[i].Task != task)
                            continue;

                        writer.WriteStartObject();
                        writer.WriteNumber("new_damage", Finite(changes[i].NewAmount));
                        writer.WriteString("script", Clean(TextLimits.TruncateUtf16(changes[i].Script ?? string.Empty, MaxScriptNameUnits)));
                        writer.WriteEndObject();
                    }
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(buffer.WrittenSpan);
        }

        /// <summary>A <c>DEATH</c> object: the type of the damage that killed, where it came from and where it was, where the avatar died, and the owner and rezzer of the source.</summary>
        internal static string Death(DamageEvent killer, UUID target, Vector3 targetPosition)
        {
            ArrayBufferWriter<byte> buffer = new ArrayBufferWriter<byte>(384);
            using (Utf8JsonWriter writer = new Utf8JsonWriter(buffer, s_options))
            {
                DamageSourceInfo source = killer?.SourceInfo;
                writer.WriteStartObject();
                writer.WriteString("code", "DEATH");
                writer.WriteNumber("type", killer?.Type ?? 0);
                writer.WriteString("source", Key(source?.Key ?? killer?.SourcePart ?? UUID.Zero));
                Position(writer, "source_pos", source?.Position ?? Vector3.Zero);
                writer.WriteString("target", Key(target));
                Position(writer, "target_pos", targetPosition);
                writer.WriteString("owner", Key(source?.Owner ?? killer?.SourceOwner ?? UUID.Zero));
                writer.WriteString("rezzer", Key(source?.Rezzer ?? UUID.Zero));
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(buffer.WrittenSpan);
        }

        /// <summary>
        /// Packs lines (each a JSON object) into messages, each a JSON array of at most <see cref="DamageRules.CombatLogMaxBytes"/> bytes, in order. A line that alone does not fit one message is left out (the builders trim
        /// a line to fit, so this does not happen to what they made).
        /// </summary>
        internal static List<string> Pack(IEnumerable<string> lines)
        {
            List<string> messages = new List<string>();
            StringBuilder message = new StringBuilder();
            int bytes = 0;

            foreach (string line in lines)
            {
                int lineBytes = Encoding.UTF8.GetByteCount(line);
                if (lineBytes + 2 > DamageRules.CombatLogMaxBytes)
                    continue;

                // "[" line "]" is lineBytes + 2; each more line adds a comma.
                if (message.Length > 0 && bytes + 1 + lineBytes + 1 > DamageRules.CombatLogMaxBytes)
                {
                    messages.Add(message.Append(']').ToString());
                    message.Clear();
                }

                if (message.Length == 0)
                {
                    message.Append('[').Append(line);
                    bytes = 1 + lineBytes;
                }
                else
                {
                    message.Append(',').Append(line);
                    bytes += 1 + lineBytes;
                }
            }

            if (message.Length > 0)
                messages.Add(message.Append(']').ToString());

            return messages;
        }

        private static void Position(Utf8JsonWriter writer, string name, Vector3 position)
        {
            writer.WriteStartArray(name);
            writer.WriteNumberValue(Finite(position.X));
            writer.WriteNumberValue(Finite(position.Y));
            writer.WriteNumberValue(Finite(position.Z));
            writer.WriteEndArray();
        }

        /// <summary>The text with each unpaired surrogate replaced by the replacement character, which JSON text cannot carry.</summary>
        private static string Clean(string text)
        {
            StringBuilder clean = null;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                bool lone = char.IsHighSurrogate(c) ? !(i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) : char.IsLowSurrogate(c) && !(i > 0 && char.IsHighSurrogate(text[i - 1]));
                if (lone)
                {
                    clean ??= new StringBuilder(text, 0, i, text.Length);
                    clean.Append('\uFFFD');
                }
                else
                {
                    clean?.Append(c);
                }
            }
            return clean == null ? text : clean.ToString();
        }

        private static string Key(UUID id)
        {
            return id.ToString();
        }

        private static float Finite(float value)
        {
            return float.IsFinite(value) ? value : 0f;
        }
    }
}
