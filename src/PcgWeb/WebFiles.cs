using System.IO.Compression;
using KronosPcg.Tools;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using static KronosPcg.Lang;

namespace PcgWeb;

/// <summary>Dateien im Browser: PCG mit Fortschritt einlesen und Ergebnisse zum Sichern anbieten (gemeinsam für alle Reiter).</summary>
public static class WebFiles
{
    private const long MaxFileSize = 200L * 1024 * 1024;
    private static int _counter;

    /// <summary>Fehler beim Einlesen eines Pakets, dessen Meldung schon in einfachen Worten für Kunden geschrieben ist.</summary>
    private sealed class PackFileException : Exception
    {
        public PackFileException(string message) : base(message)
        {
        }
    }

    private static string Megabytes(long bytes) => $"{(bytes + 512 * 1024) / (1024 * 1024)} MB";

    /// <summary>Ausweg, wenn ein ZIP nicht geht: am Rechner entpacken und den Ordner wählen.</summary>
    private static string UnzipHint => T(
        "So geht es: Entpacke das ZIP am Rechner (Windows: Rechtsklick → „Alle extrahieren“, Mac: Doppelklick) und wähle dann unten „Paket-Ordner wählen“ und dort den entpackten Ordner.",
        "Here is how: unzip it on your computer (Windows: right-click → “Extract All”, Mac: double-click), then choose “Choose the pack folder” below and select the unzipped folder.");

    /// <summary>
    /// Höchstlänge aller Namen, die die Werkstatt vergibt (PCG, KSC, Sample-Ordner; ohne Endung). Der Kronos verträgt
    /// höchstens 76 Zeichen für den ganzen Pfad einer Datei; mit 16 Zeichen bleibt auch für Samples in Unterordnern Luft.
    /// </summary>
    public const int NameLimit = 16;

    /// <summary>Name aus Grundname und Zusatz, zusammen höchstens <see cref="NameLimit"/> Zeichen (gekürzt wird der Grundname).</summary>
    public static string ShortName(string baseName, string suffix = "")
    {
        baseName = (baseName ?? "").Trim();
        var room = Math.Max(NameLimit - suffix.Length, 1);
        return (baseName.Length > room ? baseName[..room].TrimEnd() : baseName) + suffix;
    }

    /// <summary>Neuer, noch nicht vorhandener Pfad im Speicher der Seite.</summary>
    public static string NewPath(string prefix) => $"/tmp/{prefix}-{++_counter}.PCG";

    /// <summary>
    /// Liest die Datei mit Fortschrittsanzeige ein und wertet sie aus. slot.Pcg bleibt bis zum Ende stehen: Würde die
    /// Ansicht vorher umschalten, verschwände der Dateiknopf, über den der Browser die Datei gerade liest.
    /// </summary>
    public static async Task LoadAsync(PcgSlot slot, IBrowserFile file, Action refresh, IJSRuntime js)
    {
        slot.Error = null;
        slot.Progress = 0;
        slot.Status = T($"{file.Name} wird gelesen …", $"Reading {file.Name} …");
        refresh();

        var path = NewPath("pcg");
        try
        {
            // Hier geht nur eine PCG. Ein ZIP-Paket (mit Samples) gehört in „Sound einfügen“, Schritt 1.
            if (file.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                throw new PackFileException(T(
                    $"„{file.Name}“ ist ein ZIP. Hier wird eine PCG-Datei erwartet. Ein Sound-Paket als ZIP, auch mit Samples, wählst du im Reiter „Sound einfügen“ in Schritt 1.",
                    $"“{file.Name}” is a ZIP. A PCG file is expected here. Choose a sound pack as a ZIP, including samples, in the “Add a sound” tab, step 1."));
            }

            if (file.Size > MaxFileSize)
            {
                throw new InvalidDataException(T("Die Datei ist zu groß für eine PCG.", "The file is too large for a PCG."));
            }

            await using (var input = file.OpenReadStream(MaxFileSize))
            await using (var output = File.Create(path))
            {
                var buffer = new byte[1024 * 1024];
                long done = 0;
                int read;
                while ((read = await input.ReadAsync(buffer)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read));
                    done += read;
                    var percent = (int)(done * 100 / Math.Max(file.Size, 1));
                    if (percent != slot.Progress)
                    {
                        slot.Progress = percent;
                        refresh();
                    }
                }
            }

            slot.Status = T("PCG wird ausgewertet …", "Analyzing the PCG …");
            slot.Progress = -1;
            refresh();
            await js.InvokeVoidAsync("pcgPaint");

            slot.Pcg = PcgFiles.Load(path);
            slot.Path = path;
            slot.Name = file.Name;
        }
        catch (PackFileException exception)
        {
            slot.Error = exception.Message;
        }
        catch (NotSupportedException)
        {
            // Meldung aus PCG Tools ("Unsupported format"): Die Datei ist keine PCG.
            slot.Error = T($"„{file.Name}“ ist keine PCG-Datei. Hier wird die Datei mit der Endung .PCG erwartet.",
                $"“{file.Name}” is not a PCG file. The file ending in .PCG is expected here.");
        }
        catch (Exception exception)
        {
            slot.Error = T($"{file.Name} konnte nicht gelesen werden: {exception.Message}", $"{file.Name} could not be read: {exception.Message}");
        }
        finally
        {
            slot.Status = null;
        }
    }

    /// <summary>Kopiert eine gewählte Datei in den Speicher der Seite (ohne sie auszuwerten).</summary>
    public static async Task CopyAsync(IBrowserFile file, string path)
    {
        if (file.Size > MaxFileSize)
        {
            throw new IOException(T($"„{file.Name}“ ist mit {Megabytes(file.Size)} zu groß für die Werkstatt im Browser (höchstens {Megabytes(MaxFileSize)} je Datei).",
                $"“{file.Name}” is too large for the toolbox in the browser ({Megabytes(file.Size)}, at most {Megabytes(MaxFileSize)} per file)."));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var input = file.OpenReadStream(MaxFileSize);
        await using var output = File.Create(path);
        await input.CopyToAsync(output);
    }

    /// <summary>Eine Sample-Bank aus einer Auswahl: ihre KSC liegt (mit der _UserBank.KSC, wenn vorhanden) in einem eigenen Ordner im Speicher der Seite.</summary>
    /// <param name="Folder">Ordner der KSC innerhalb der Auswahl; der Sample-Ordner der Bank liegt darin unter dem Namen der Bank.</param>
    public sealed record PickedBank(string Name, string KscPath, string Folder, string Id, int Multisamples, bool HasUserBank);

    private static bool HasExtension(string name, string extension) =>
        name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(name).StartsWith("._");

    /// <summary>Liest alle KSC-Dateien einer Auswahl (kleine Textdateien) und liefert die Sample-Bänke darin, die größte zuerst.</summary>
    public static async Task<List<PickedBank>> ReadBanksAsync(PickedFiles picked, string dir)
    {
        var folders = new Dictionary<string, string>();
        foreach (var (file, path) in picked.All.Where(item => HasExtension(item.Path, ".KSC")))
        {
            var folder = PickedFiles.Folder(path);
            if (!folders.TryGetValue(folder, out var target))
            {
                folders[folder] = target = Path.Combine(dir, "b" + folders.Count);
            }

            await CopyAsync(file, Path.Combine(target, file.Name));
        }

        var banks = new List<PickedBank>();
        foreach (var (folder, target) in folders)
        {
            foreach (var ksc in Directory.GetFiles(target).Where(path => !path.EndsWith("_UserBank.KSC", StringComparison.OrdinalIgnoreCase)))
            {
                if (SampleAttach.BankInfo(ksc) is { } info)
                {
                    var name = Path.GetFileNameWithoutExtension(ksc);
                    banks.Add(new PickedBank(name, ksc, folder, info.Id, info.Multisamples, File.Exists(Path.Combine(target, name + "_UserBank.KSC"))));
                }
            }
        }

        return banks.OrderByDescending(bank => bank.Multisamples).ToList();
    }

    /// <summary>
    /// Multisample- und Sample-Dateien einer Bank aus der Auswahl, mit ihrem Pfad innerhalb des Sample-Ordners der Bank.
    /// Leer, wenn die Auswahl keine Ordner kennt (einzeln gewählte Dateien): Dann ist nicht sicher, was wohin gehört.
    /// </summary>
    public static List<(IBrowserFile File, string Rel)> BankSamples(PickedFiles picked, PickedBank bank)
    {
        if (!picked.Paths.Any(path => path.Contains('/')))
        {
            return new List<(IBrowserFile, string)>();
        }

        var prefix = (bank.Folder.Length > 0 ? bank.Folder + "/" : "") + bank.Name + "/";
        return picked.All.Where(item => (HasExtension(item.Path, ".KMP") || HasExtension(item.Path, ".KSF")) &&
                                        item.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(item => (item.File, item.Path[prefix.Length..])).ToList();
    }

    /// <summary>Name nur aus Zeichen, die der Kronos in Dateinamen sicher verträgt, und höchstens <see cref="NameLimit"/> lang.</summary>
    public static string SafeName(string name)
    {
        var kept = new string((name ?? "").Select(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_' or '+' ? c : ' ').ToArray());
        var clean = string.Join(" ", kept.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return ShortName(clean.Length == 0 ? T("Paket", "Pack") : clean);
    }

    /// <summary>
    /// Sound-Paket als ZIP: entpackt es in einen eigenen Ordner und lädt die eine PCG darin. Liefert den Pfad der KSC
    /// der Sample-Bank des Pakets (oder null, wenn keine dabei ist). Ordner im ZIP werden beibehalten, weil die KSC
    /// ihre Samples im Ordner gleichen Namens erwartet.
    /// </summary>
    public static async Task<string> LoadZipPackAsync(PcgSlot slot, IBrowserFile file, Action refresh, IJSRuntime js)
    {
        slot.Error = null;
        slot.Progress = -1;
        slot.Status = T($"{file.Name} wird gelesen …", $"Reading {file.Name} …");
        refresh();
        string ksc = null;
        try
        {
            if (file.Size > MaxFileSize)
            {
                throw new PackFileException(T(
                    $"„{file.Name}“ ist mit {Megabytes(file.Size)} zu groß, um es hier im Browser zu entpacken (höchstens {Megabytes(MaxFileSize)}). {UnzipHint}",
                    $"“{file.Name}” is too large to unzip here in the browser ({Megabytes(file.Size)}, at most {Megabytes(MaxFileSize)}). {UnzipHint}"));
            }

            var dir = $"/tmp/paket-{++_counter}";
            var zipPath = dir + ".zip";
            await CopyAsync(file, zipPath);
            slot.Status = T("Paket wird entpackt …", "Unpacking the pack …");
            refresh();
            await js.InvokeVoidAsync("pcgPaint");

            ZipArchive opened;
            try
            {
                opened = ZipFile.OpenRead(zipPath);
            }
            catch (InvalidDataException)
            {
                throw new PackFileException(T(
                    $"„{file.Name}“ lässt sich nicht als ZIP öffnen. Entweder ist der Download nicht vollständig (dann bitte noch einmal herunterladen) oder es ist ein anderes Archiv, zum Beispiel RAR oder 7z. {UnzipHint}",
                    $"“{file.Name}” cannot be opened as a ZIP. Either the download is incomplete (please download it again) or it is a different archive, such as RAR or 7z. {UnzipHint}"));
            }

            using (var zip = opened)
            {
                var entries = zip.Entries.Where(entry => entry.Name.Length > 0 && !entry.FullName.StartsWith("__MACOSX") && !entry.Name.StartsWith("._")).ToList();
                if (entries.Count > 5000 || entries.Sum(entry => entry.Length) > MaxFileSize * 2)
                {
                    throw new InvalidDataException(T("Das ZIP ist zu groß für ein Sound-Paket.", "The ZIP is too large for a sound pack."));
                }

                foreach (var entry in entries)
                {
                    var target = Path.GetFullPath(Path.Combine(dir, entry.FullName));
                    if (!target.StartsWith(dir + "/"))
                    {
                        throw new InvalidDataException(T("Das ZIP enthält ungültige Pfade.", "The ZIP contains invalid paths."));
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    try
                    {
                        entry.ExtractToFile(target, true);
                    }
                    catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
                    {
                        // Unbekanntes Kompressionsverfahren oder beschädigter Eintrag
                        throw new PackFileException(T(
                            $"„{file.Name}“ ist mit einem Verfahren gepackt, das der Browser nicht entpacken kann, oder beschädigt. {UnzipHint} Meldet Windows beim Entpacken „ungültig“, nimm das kostenlose Programm 7-Zip (7-zip.org).",
                            $"“{file.Name}” was packed with a method the browser cannot unpack, or it is damaged. {UnzipHint} If Windows reports the ZIP as invalid when unzipping, use the free program 7-Zip (7-zip.org)."));
                    }
                }
            }

            File.Delete(zipPath);
            var pcgs = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Where(path => path.EndsWith(".PCG", StringComparison.OrdinalIgnoreCase)).ToList();
            if (pcgs.Count == 0 && Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Any(path => path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
            {
                throw new PackFileException(T(
                    $"In „{file.Name}“ steckt ein weiteres ZIP statt der Paket-Dateien. Entpacke „{file.Name}“ am Rechner und wähle hier das ZIP, das darin liegt.",
                    $"“{file.Name}” contains another ZIP instead of the pack files. Unzip “{file.Name}” on your computer and choose the ZIP inside it here."));
            }

            if (pcgs.Count != 1)
            {
                throw new PackFileException(pcgs.Count == 0
                    ? T($"In „{file.Name}“ ist keine PCG. Ein Sound-Paket für den Kronos enthält genau eine PCG-Datei.",
                        $"There is no PCG in “{file.Name}”. A Kronos sound pack contains exactly one PCG file.")
                    : T($"In „{file.Name}“ liegen mehrere PCGs ({string.Join(", ", pcgs.Select(Path.GetFileName))}). Entpacke das ZIP am Rechner und wähle unten mit „Paket-Ordner wählen“ den Ordner des Pakets, das du einfügen willst.",
                        $"“{file.Name}” holds several PCGs ({string.Join(", ", pcgs.Select(Path.GetFileName))}). Unzip it on your computer and use “Choose the pack folder” below to select the folder of the pack you want to add."));
            }

            slot.Status = T("PCG wird ausgewertet …", "Analyzing the PCG …");
            refresh();
            await js.InvokeVoidAsync("pcgPaint");
            slot.Pcg = PcgFiles.Load(pcgs[0]);
            slot.Path = pcgs[0];
            slot.Name = file.Name;
            ksc = Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
                .Where(path => path.EndsWith(".KSC", StringComparison.OrdinalIgnoreCase) && !path.EndsWith("_UserBank.KSC", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault(path => SampleAttach.BankInfo(path) != null);
        }
        catch (PackFileException exception)
        {
            slot.Error = exception.Message;
        }
        catch (Exception exception)
        {
            slot.Error = T($"{file.Name} konnte nicht gelesen werden: {exception.Message}", $"{file.Name} could not be read: {exception.Message}");
        }
        finally
        {
            slot.Status = null;
        }

        return ksc;
    }

    /// <summary>
    /// Sound-Paket als entpackter Ordner (PCG, KSC-Dateien und Sample-Ordner): kopiert die Dateien mit ihren Pfaden in
    /// den Speicher der Seite und lädt die eine PCG darin. Liefert wie beim ZIP den Pfad der KSC der Sample-Bank
    /// des Pakets (oder null).
    /// </summary>
    public static async Task<string> LoadFolderPackAsync(PcgSlot slot, PickedFiles picked, Action refresh, IJSRuntime js)
    {
        slot.Error = null;
        slot.Progress = -1;
        slot.Status = T("Paket-Ordner wird gelesen …", "Reading the pack folder …");
        refresh();
        string ksc = null;
        try
        {
            var wanted = picked.All.Where(item => new[] { ".PCG", ".KSC", ".KMP", ".KSF" }.Any(extension => HasExtension(item.Path, extension))).ToList();
            var pcgs = wanted.Where(item => HasExtension(item.Path, ".PCG")).ToList();
            if (pcgs.Count != 1)
            {
                throw new InvalidDataException(pcgs.Count == 0
                    ? T("In diesem Ordner ist keine PCG.", "There is no PCG in this folder.")
                    : T("In diesem Ordner liegen mehrere PCGs. Wähle den Ordner eines einzelnen Sound-Pakets.", "This folder holds several PCGs. Choose the folder of a single sound pack."));
            }

            var folderBytes = wanted.Sum(item => item.File.Size);
            if (wanted.Count > 5000 || folderBytes > MaxFileSize * 2)
            {
                throw new PackFileException(T(
                    $"Der Ordner ist mit {Megabytes(folderBytes)} an Sounds und Samples zu groß für die Werkstatt im Browser (höchstens {Megabytes(MaxFileSize * 2)}). Bitte melde dich bei uns, wir helfen dir mit dem Paket weiter.",
                    $"The folder holds {Megabytes(folderBytes)} of sounds and samples, too much for the toolbox in the browser (at most {Megabytes(MaxFileSize * 2)}). Please contact us and we will help you with the pack."));
            }

            var dir = $"/tmp/paket-{++_counter}";
            for (var index = 0; index < wanted.Count; index++)
            {
                if (index % 5 == 0)
                {
                    slot.Status = T($"Paket-Ordner wird gelesen … {index + 1}/{wanted.Count}", $"Reading the pack folder … {index + 1}/{wanted.Count}");
                    refresh();
                }

                var target = Path.GetFullPath(Path.Combine(dir, wanted[index].Path));
                if (!target.StartsWith(dir + "/"))
                {
                    throw new InvalidDataException(T("Der Ordner enthält ungültige Pfade.", "The folder contains invalid paths."));
                }

                await CopyAsync(wanted[index].File, target);
            }

            slot.Status = T("PCG wird ausgewertet …", "Reading the PCG …");
            refresh();
            await js.InvokeVoidAsync("pcgPaint");
            var pcgPath = Path.GetFullPath(Path.Combine(dir, pcgs[0].Path));
            slot.Pcg = PcgFiles.Load(pcgPath);
            slot.Path = pcgPath;
            slot.Name = pcgs[0].File.Name;
            ksc = Directory.GetFiles(Path.GetDirectoryName(pcgPath)!)
                .Where(path => path.EndsWith(".KSC", StringComparison.OrdinalIgnoreCase) && !path.EndsWith("_UserBank.KSC", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault(path => SampleAttach.BankInfo(path) != null);
        }
        catch (PackFileException exception)
        {
            slot.Error = exception.Message;
        }
        catch (Exception exception)
        {
            slot.Error = T($"Der Ordner konnte nicht gelesen werden: {exception.Message}", $"The folder could not be read: {exception.Message}");
        }
        finally
        {
            slot.Status = null;
        }

        return ksc;
    }

    /// <summary>Fertiges Paket (PCG, KSC-Dateien, Sample-Ordner) als ein ZIP zum Sichern anbieten.</summary>
    /// <param name="files">Pfad im ZIP → Datei im Speicher der Seite</param>
    public static async Task<string> SaveZipAsync(IJSRuntime js, IReadOnlyList<(string Entry, string Path)> files, string wantedName)
    {
        var name = string.Concat((wantedName ?? "paket").Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == '/' ? '_' : c));
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            foreach (var (entryName, path) in files)
            {
                var entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
                await using var entryStream = entry.Open();
                await using var input = File.OpenRead(path);
                await input.CopyToAsync(entryStream);
            }
        }

        var status = await js.InvokeAsync<string>("pcgSave", name + ".zip", stream.ToArray());
        return status switch
        {
            "saved" => T($"Gesichert als {name}.zip (Download-Ordner). Entpacken und den Inhalt auf den Stick kopieren.", $"Saved as {name}.zip (Downloads folder). Unzip it and copy the contents to the USB stick."),
            "declined" => T("Nicht gesichert.", "Not saved."),
            _ => T($"Sichern hat nicht geklappt ({status}).", $"Saving did not work ({status})."),
        };
    }

    /// <summary>
    /// Bietet die neue PCG zum Sichern an. Im claude.ai-Viewer als ZIP (der Viewer erlaubt kein .PCG), sonst
    /// (lokale Werkstatt, eigene Adresse) direkt als .PCG. Liefert einen Satz für die Anzeige.
    /// </summary>
    public static async Task<string> SaveAsync(IJSRuntime js, string pcgPath, string wantedName)
    {
        var name = string.Concat((wantedName ?? "ergebnis").Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == '/' ? '_' : c));
        if (!name.EndsWith(".PCG", StringComparison.OrdinalIgnoreCase))
        {
            name += ".PCG";
        }

        if (name.Length - 4 > NameLimit)
        {
            return T($"Der Name ist zu lang: höchstens {NameLimit} Zeichen, sonst findet der Kronos die Datei nicht.", $"The name is too long: {NameLimit} characters at most, otherwise the Kronos cannot find the file.");
        }

        var asZip = await js.InvokeAsync<bool>("pcgNeedsZip");
        var bytes = await File.ReadAllBytesAsync(pcgPath);
        if (asZip)
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
                await using var entryStream = entry.Open();
                await entryStream.WriteAsync(bytes);
            }

            bytes = stream.ToArray();
        }

        var status = await js.InvokeAsync<string>("pcgSave", asZip ? Path.GetFileNameWithoutExtension(name) + ".zip" : name, bytes);
        return status switch
        {
            "saved" when asZip => T("Gesichert. In der ZIP liegt die PCG.", "Saved. The PCG is inside the ZIP."),
            "saved" => T($"Gesichert als {name} (Download-Ordner).", $"Saved as {name} (Downloads folder)."),
            "declined" => T("Nicht gesichert.", "Not saved."),
            _ => T($"Sichern hat nicht geklappt ({status}).", $"Saving did not work ({status})."),
        };
    }
}
