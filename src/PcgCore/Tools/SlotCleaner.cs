// Leere Plätze säubern, bevor ein Paket entsteht. Ein „leerer“ Platz (ohne Namen oder „Init Program“) enthält am Kronos
// oft noch die Daten eines früheren Sounds, samt Verweisen auf EXs-Libraries und fremde Sample-Bänke. Der Kronos sieht
// das beim Laden mit „Load Required Samples“ und verlangt dann z. B. EXs10, obwohl kein Sound im Paket es braucht.
// Deshalb bekommt jeder leere Platz, der von den anderen leeren Plätzen seiner Bank abweicht, deren saubere Fassung.
// Nur für Pakete gedacht, nie für die Dateien eines Kunden. Plätze, die eine Combi (Programs) oder ein Program
// (Wave Sequences) nutzt, bleiben unangetastet, auch wenn sie „Init“ heißen.
using System;
using System.Collections.Generic;
using System.Linq;
using PcgTools.Model.Common.Synth.MemoryAndFactory;
using PcgTools.Model.Common.Synth.Meta;
using PcgTools.Model.Common.Synth.PatchCombis;
using PcgTools.Model.Common.Synth.PatchPrograms;

namespace KronosPcg.Tools
{
    public static class SlotCleaner
    {
        /// <summary>
        /// Säubert die leeren Plätze dieser Program- und Wave-Sequence-Bänke im Speicher (pcg.Content). Die Prüfsummen
        /// stimmen danach nicht mehr: Wer ändert, muss die Datei mit SaveFile schreiben.
        /// </summary>
        /// <returns>Gesäuberte Plätze, z. B. „Program U-FF004“.</returns>
        public static List<string> Clean(IPcgMemory pcg, IEnumerable<string> programBanks, IEnumerable<string> waveSequenceBanks)
        {
            var content = pcg.Content;
            var cleaned = new List<string>();

            var usedPrograms = new HashSet<IPatch>(Loaded(pcg.CombiBanks).Cast<ICombi>()
                .SelectMany(combi => combi.Timbres.TimbresCollection)
                .Where(timbre => timbre.UsedProgram != null).Select(timbre => (IPatch)timbre.UsedProgram));
            foreach (var bank in Banks(pcg.ProgramBanks, programBanks).Cast<IProgramBank>().Where(bank => bank.Type != BankType.EType.Gm))
            {
                var hd1 = bank.BankSynthesisType == ProgramBank.SynthesisType.Hd1;
                CleanBank("Program", bank, usedPrograms, patch => hd1 && !ProgramIsClean(content, patch), cleaned, content);
            }

            if (pcg.WaveSequenceBanks != null)
            {
                var usedSequences = new HashSet<IPatch>(Loaded(pcg.ProgramBanks).Cast<IProgram>()
                    .SelectMany(program => program.UsedWaveSequences).Where(sequence => sequence != null).Cast<IPatch>());
                foreach (var bank in Banks(pcg.WaveSequenceBanks, waveSequenceBanks))
                {
                    CleanBank("Wave Sequence", bank, usedSequences, patch => !WaveSequenceIsClean(content, patch), cleaned, content);
                }
            }

            return cleaned;
        }

        /// <summary>
        /// Vorlage ist die häufigste Fassung der leeren Plätze der Bank (beim Kronos sind leere Plätze sonst gleich).
        /// Gibt es keine Fassung, die mindestens zweimal vorkommt, bleibt die Bank, wie sie ist.
        /// </summary>
        private static void CleanBank(string kind, IBank bank, HashSet<IPatch> used, Func<IPatch, bool> dirty, List<string> cleaned, byte[] content)
        {
            var empty = bank.Patches.Where(patch => patch.IsEmptyOrInit && !used.Contains(patch)).ToList();
            var groups = empty.GroupBy(patch => Convert.ToBase64String(content, patch.ByteOffset, patch.ByteLength))
                .Where(group => group.Count() >= 2 && !dirty(group.First()))
                .OrderByDescending(group => group.Count()).ToList();
            if (groups.Count == 0)
            {
                return;
            }

            var template = groups[0].First();
            foreach (var patch in empty.Where(patch => patch.ByteLength == template.ByteLength &&
                                                       !content.AsSpan(patch.ByteOffset, patch.ByteLength)
                                                           .SequenceEqual(content.AsSpan(template.ByteOffset, template.ByteLength))))
            {
                Array.Copy(content, template.ByteOffset, content, patch.ByteOffset, patch.ByteLength);
                cleaned.Add($"{kind} {patch.Id}");
            }
        }

        /// <summary>HD-1-Program: Jede Zone nutzt nichts oder ein Multisample aus dem Kronos-ROM (keine EXs, keine eigenen Samples, keine Wave Sequence).</summary>
        private static bool ProgramIsClean(byte[] content, IPatch program)
        {
            for (var osc = 0; osc < 2; osc++)
            {
                for (var zone = 0; zone < 8; zone++)
                {
                    var offset = program.ByteOffset + 2774 + osc * 466 + zone * 22;
                    if (content[offset] != 0 && !IsRom(content, offset))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        /// <summary>Wave Sequence: Jeder Schritt (64 zu 34 Bytes ab Byte 40) nutzt nichts oder ein ROM-Multisample.</summary>
        private static bool WaveSequenceIsClean(byte[] content, IPatch sequence)
        {
            for (var step = 0; step < 64; step++)
            {
                var offset = sequence.ByteOffset + 40 + step * 34;
                if (content[offset] != 0 && !IsRom(content, offset))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Multisample (Typ 1) aus dem Kronos-ROM: Kennung „KORG“ … mit Nummer 0 (siehe PackCheck).</summary>
        private static bool IsRom(byte[] content, int offset) =>
            content[offset] == 1 && content[offset + 1] == 'K' && content[offset + 2] == 'O' && content[offset + 3] == 'R' &&
            content[offset + 4] == 'G' && content[offset + 15] == 0 && content[offset + 16] == 0;

        private static IEnumerable<IBank> Banks(IBanks banks, IEnumerable<string> ids)
        {
            var wanted = new HashSet<string>(ids ?? Enumerable.Empty<string>());
            return banks?.BankCollection.Where(bank => bank.IsLoaded && wanted.Contains(bank.Id)) ?? Enumerable.Empty<IBank>();
        }

        private static IEnumerable<IPatch> Loaded(IBanks banks) =>
            banks?.BankCollection.Where(bank => bank.IsLoaded).SelectMany(bank => bank.Patches) ?? Enumerable.Empty<IPatch>();
    }
}
