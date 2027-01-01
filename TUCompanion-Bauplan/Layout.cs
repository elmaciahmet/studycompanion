// Zwei Layout-Regeln aus dem Bauplan. Reines C# ohne WinUI, damit sie sich einzeln testen lassen.
using System;
using System.Collections.Generic;
using System.Linq;

namespace StudyCompanion.Helpers
{
    /// <summary>Lage einer Fahne im Drei-Wochen-Band. Spalte und Zeile zählen ab 0.</summary>
    public sealed class BandPlatz
    {
        public int Index;         // Stelle in der übergebenen Liste
        public int Spalte;        // erste belegte Tagesspalte
        public int Zeile;
        public bool NachLinks;    // Farbstrich rechts, Text rechtsbündig
    }

    public static class BandLayout
    {
        public const int Tage = 21;
        public const int Breite = 5; // eine Fahne ist fünf Tagesspalten breit

        public static List<BandPlatz> Berechne(IReadOnlyList<DateTime> faellig, DateTime heute)
        {
            var belegtBis = new List<int>();
            var plaetze = new List<BandPlatz>();
            var sichtbar = faellig
                .Select((d, i) => new { Index = i, Zeitpunkt = d, Tag = (d.Date - heute.Date).Days })
                .Where(x => x.Tag >= 0 && x.Tag < Tage)
                .OrderBy(x => x.Zeitpunkt);
            foreach (var x in sichtbar)
            {
                // Am rechten Rand klappt die Fahne nach links, sonst ragt sie hinaus
                bool links = x.Tag > Tage - Breite;
                int von = links ? x.Tag - Breite + 1 : x.Tag;
                int zeile = belegtBis.FindIndex(bis => bis < von);
                if (zeile < 0) { zeile = belegtBis.Count; belegtBis.Add(-1); }
                belegtBis[zeile] = von + Breite - 1;
                plaetze.Add(new BandPlatz { Index = x.Index, Spalte = von, Zeile = zeile, NachLinks = links });
            }
            return plaetze;
        }
    }

    /// <summary>Lage eines Termins in der Tagesspalte: Spur 0 bis Spuren-1.</summary>
    public sealed class SpurPlatz
    {
        public int Index;
        public int Spur;
        public int Spuren;        // Blockbreite = Spaltenbreite / Spuren
    }

    public static class StundenplanLayout
    {
        /// <summary>Termine eines Tages in Minuten seit Mitternacht. Überschneidungen kommen nebeneinander.</summary>
        public static List<SpurPlatz> Berechne(IReadOnlyList<(int Start, int Ende)> termine)
        {
            var fertig = new List<SpurPlatz>();
            var gruppe = new List<SpurPlatz>();
            int gruppenEnde = -1;

            void Abschliessen()
            {
                int n = gruppe.Count == 0 ? 0 : gruppe.Max(g => g.Spur) + 1;
                foreach (var g in gruppe) g.Spuren = n;
                fertig.AddRange(gruppe);
                gruppe.Clear();
                gruppenEnde = -1;
            }

            foreach (int i in Enumerable.Range(0, termine.Count).OrderBy(i => termine[i].Start))
            {
                var t = termine[i];
                if (gruppe.Count > 0 && t.Start >= gruppenEnde) Abschliessen();
                var belegt = new HashSet<int>(gruppe.Where(g => termine[g.Index].Ende > t.Start).Select(g => g.Spur));
                int spur = 0;
                while (belegt.Contains(spur)) spur++;
                gruppe.Add(new SpurPlatz { Index = i, Spur = spur });
                gruppenEnde = Math.Max(gruppenEnde, t.Ende);
            }
            Abschliessen();
            return fertig;
        }
    }
}
