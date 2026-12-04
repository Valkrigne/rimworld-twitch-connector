using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Valkrigne.StatusReadout
{
    /// <summary>
    /// Extra one-line status readouts directly under the date/season readout (bottom right of the map), shared by
    /// any mod that ships this DLL. Register a line from your Mod constructor; return null from its text to hide it.
    /// <para>
    /// GlobalControls builds that corner bottom-up through GlobalControlsUtility helpers that each draw above
    /// curBaseY and then move it up (DoTimespeedControls, DoRealtimeClock, DoDate, ...). Running before DoDate,
    /// this draws its lines at curBaseY and moves it up, so the date block and everything above sit higher.
    /// </para>
    /// <para>
    /// Several mods can ship this DLL: they all bind to whichever copy loads first. If two copies are ever loaded,
    /// each patches DoDate once and draws its own lines, and the lines still stack. Keep the API additive so
    /// mods built against an older copy keep working.
    /// </para>
    /// Everything here runs on the main thread.
    /// </summary>
    public static class StatusReadout
    {
        public const float LineHeight = 22f;
        private const string HarmonyId = "valkrigne.statusreadout";

        private sealed class Line
        {
            public string id;
            public Func<string> text;
            public Func<Color> color;
            public Func<string> tooltip;
            public int tipId;
        }

        private static readonly List<Line> lines = new List<Line>();
        private static bool patched;

        /// <summary>
        /// Adds a line, or replaces the one with the same <paramref name="id"/> (use your packageId).
        /// Lines are drawn top to bottom in the order they were first registered.
        /// </summary>
        /// <param name="text">The line's text each frame; null or empty hides it. Kept to one line, cut with "..." if too long.</param>
        /// <param name="color">Its color each frame; white if null.</param>
        /// <param name="tooltip">Shown on hover, built only then; no tooltip if null.</param>
        public static void Register(string id, Func<string> text, Func<Color> color = null, Func<string> tooltip = null)
        {
            if (id.NullOrEmpty())
                throw new ArgumentException("A status line needs an id.", nameof(id));
            if (text == null)
                throw new ArgumentNullException(nameof(text));
            var line = new Line { id = id, text = text, color = color, tooltip = tooltip, tipId = StableHash(id) };
            int index = lines.FindIndex(l => l.id == id);
            if (index >= 0)
                lines[index] = line;
            else
                lines.Add(line);
            EnsurePatched();
        }

        public static void Unregister(string id) => lines.RemoveAll(l => l.id == id);

        private static void EnsurePatched()
        {
            if (patched)
                return;
            patched = true;
            var method = AccessTools.Method(typeof(GlobalControlsUtility), "DoDate");
            if (method == null)
            {
                Log.Error("[Status Readout] GlobalControlsUtility.DoDate wasn't found; status lines won't be shown on this game version.");
                return;
            }
            new Harmony(HarmonyId).Patch(method, prefix: new HarmonyMethod(typeof(StatusReadout), nameof(DoDatePrefix)));
        }

        // Positional (__0, __1, __2) so this doesn't depend on the game's parameter names:
        // DoDate(float leftX, float width, ref float curBaseY).
        private static void DoDatePrefix(float __0, float __1, ref float __2)
        {
            for (int i = lines.Count - 1; i >= 0; i--) // bottom-up, so the first registered is on top
            {
                Line line = lines[i];
                string text;
                Color color;
                try
                {
                    text = line.text();
                    if (text.NullOrEmpty())
                        continue;
                    color = line.color?.Invoke() ?? Color.white;
                }
                catch (Exception e)
                {
                    Log.ErrorOnce("[Status Readout] Status line '" + line.id + "' failed: " + e, line.tipId);
                    continue;
                }
                Draw(new Rect(__0, __2 - LineHeight, __1, LineHeight), line, text, color);
                __2 -= LineHeight;
            }
        }

        private static void Draw(Rect rect, Line line, string text, Color color)
        {
            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.MiddleRight; // matches the right-aligned date text
            bool wrap = Text.WordWrap;
            Text.WordWrap = false; // the date column is narrow
            Rect label = new Rect(rect.x, rect.y, rect.width - 7f, rect.height);
            GUI.color = color;
            Widgets.Label(label, text.Truncate(label.width));
            GUI.color = Color.white;
            Text.WordWrap = wrap;
            Text.Anchor = TextAnchor.UpperLeft;
            if (line.tooltip != null)
            {
                Func<string> tooltip = line.tooltip;
                TooltipHandler.TipRegion(rect, () => tooltip() ?? "", line.tipId);
            }
        }

        // string.GetHashCode isn't guaranteed stable; tooltip ids should be.
        private static int StableHash(string text)
        {
            unchecked
            {
                int hash = (int)2166136261;
                foreach (char c in text)
                    hash = (hash ^ c) * 16777619;
                return hash;
            }
        }
    }
}
