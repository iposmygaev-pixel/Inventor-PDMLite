using System.Runtime.InteropServices;
using System.Text;

namespace CollectComponents;

/// <summary>
/// Сбор файлов Inventor по списку имён — в одну папку, вместе с зависимостями сборок на всех уровнях.
/// Отдельная утилита (не часть PdmLite): список — из буфера обмена или файла, поиск — по имени только
/// в указанной папке, зависимости — через Apprentice (Inventor или Inventor View). Ничего не копирует,
/// пока пользователь не подтвердит.
/// </summary>
internal static class Program
{
    /// <summary>Журнал: всё, что видно в окне, — ещё и в файл (чтобы прислать при проблеме).</summary>
    internal static string LogPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PdmLite", "logs",
        $"collect-components-{DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture)}.log");

    [STAThread] // буфер обмена, окна выбора папок и Apprentice — в однопоточном апартаменте
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.InputEncoding = Encoding.UTF8;
        Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
        var log = new StreamWriter(LogPath, append: false, new UTF8Encoding(true)) { AutoFlush = true };
        Console.SetOut(new TeeWriter(Console.Out, log));
        Console.WriteLine($"Журнал: {LogPath}");
        try
        {
            return Run(Options.Parse(args));
        }
        catch (Exception ex)
        {
            Error($"Ошибка: {ex.Message}");
            return 1;
        }
        finally
        {
            Console.WriteLine();
            Console.WriteLine($"Полный журнал: {LogPath}");
            Console.WriteLine("Нажмите Enter, чтобы закрыть окно.");
            Console.ReadLine();
            log.Dispose();
        }
    }

    private static int Run(Options options)
    {
        Title("Сбор файлов Inventor по списку");

        // 1. Список
        var names = Collector.ParseNames(options.List is { } list ? File.ReadAllLines(list) : ReadClipboard());
        if (names.Count == 0)
        {
            Error("Список пуст. Скопируйте имена файлов (Inventor: «Ненайденные файлы» → «Копировать имена») и запустите снова.");
            return 1;
        }
        Ok($"В списке файлов: {names.Count}" + (options.List is null ? " (из буфера обмена)" : $" (из {options.List})"));
        foreach (var name in names.Take(10))
            Console.WriteLine($"  {name}");
        if (names.Count > 10)
            Console.WriteLine($"  … и ещё {names.Count - 10}");

        // 2. Папки
        var source = options.Source ?? PickFolder("Папка с компонентами — где искать (с подпапками)");
        if (source is null || !Directory.Exists(source))
        {
            Error("Не выбрана папка для поиска.");
            return 1;
        }
        Console.WriteLine($"Ищу в: {source}");
        var collector = new Collector(source);
        Console.WriteLine($"Файлов в папке: {collector.FileCount}");

        // 3. Apprentice
        string? why = null;
        using var apprentice = options.NoDependencies ? null : Apprentice.TryStart(out why);
        if (!options.NoDependencies)
        {
            if (apprentice is null)
                Error($"Apprentice не запустился — зависимости не будут собраны ({why}).");
            else
                Ok("Apprentice запущен — читаю зависимости сборок.");
        }

        // 4. Поиск с зависимостями
        Console.WriteLine();
        var result = collector.Collect(names, apprentice, Console.WriteLine);

        Console.WriteLine();
        Title("Итог");
        Ok($"Найдено: из списка {result.Found.Count(f => f.Root is null)}, в составе {result.Found.Count(f => f.Root is not null)} (по папкам компонентов)");
        foreach (var group in result.Found.Where(f => f.Root is not null).GroupBy(f => f.Root!))
            Console.WriteLine($"  {Path.GetFileNameWithoutExtension(group.Key)}\\ — {group.Count()} файлов");
        if (result.Missing.Count > 0)
        {
            Error($"Не найдено: {result.Missing.Count}");
            foreach (var missing in result.Missing)
                Console.WriteLine($"  {missing}");
        }
        foreach (var warning in result.Warnings)
            Warn(warning);

        if (result.Found.Count == 0)
            return 1;

        // 5. Копирование — только после подтверждения
        var target = options.Target ?? PickFolder("Папка, куда скопировать найденные файлы");
        if (target is null)
        {
            Error("Не выбрана папка для результата — ничего не скопировано.");
            return 1;
        }
        if (collector.IsInsideSource(target))
            Warn("Папка результата — внутри папки поиска: при следующем запуске копии найдутся как файлы-дубликаты.");
        Console.WriteLine();
        Console.Write($"Скопировать в «{target}» (компоненты списка — в папку, их состав — в подпапки, каждый файл один раз)? (Д/Н): ");
        var answer = Console.ReadLine()?.Trim().ToLowerInvariant();
        if (answer is not ("д" or "да" or "y" or "yes" or "l"))
        {
            Warn("Отменено — ничего не скопировано.");
            return 0;
        }

        target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        var report = collector.Copy(result, target);
        File.Copy(LogPath, Path.Combine(target, "_журнал.txt"), overwrite: true);
        Ok($"Скопировано: {result.Found.Count}. Отчёт: {report}");
        return 0;
    }

    private static IEnumerable<string> ReadClipboard()
    {
        var text = Clipboard.ContainsText() ? Clipboard.GetText() : "";
        return text.Split(["\r\n", "\n"], StringSplitOptions.None);
    }

    private static string? PickFolder(string title)
    {
        Console.WriteLine($"{title}…");
        using var dialog = new FolderBrowserDialog { Description = title, UseDescriptionForTitle = true, ShowNewFolderButton = true };
        return dialog.ShowDialog() == DialogResult.OK ? dialog.SelectedPath : null;
    }

    private static void Title(string text) => Write(text, ConsoleColor.Cyan);
    private static void Ok(string text) => Write(text, ConsoleColor.Green);
    private static void Warn(string text) => Write(text, ConsoleColor.Yellow);
    private static void Error(string text) => Write(text, ConsoleColor.Red);

    private static void Write(string text, ConsoleColor color)
    {
        var previous = Console.ForegroundColor;
        Console.ForegroundColor = color;
        Console.WriteLine(text);
        Console.ForegroundColor = previous;
    }
}

/// <summary>Параметры командной строки (все необязательные: без них — диалоги).</summary>
internal sealed record Options(string? List, string? Source, string? Target, bool NoDependencies)
{
    public static Options Parse(string[] args)
    {
        string? Value(string name)
        {
            var i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
        return new Options(Value("--list"), Value("--source"), Value("--target"),
            args.Any(a => a.Equals("--no-deps", StringComparison.OrdinalIgnoreCase)));
    }
}

/// <summary>
/// Apprentice Server через позднее связывание (без сборок Inventor): открыть документ и прочитать его ссылки.
/// </summary>
internal sealed class Apprentice : IDisposable, IReferenceReader
{
    private dynamic? _server;

    private Apprentice(object server) => _server = server;

    /// <summary>Имена COM, под которыми Inventor регистрирует Apprentice (зависит от версии), и его постоянный CLSID.</summary>
    private static readonly string[] ProgIds = ["Inventor.ApprenticeServer", "Inventor.ApprenticeServerComponent"];
    private static readonly Guid ApprenticeClsid = new("C343ED84-A129-11D3-B799-0060B0F159EF");

    public static Apprentice? TryStart(out string? reason)
    {
        var errors = new List<string>();
        var types = ProgIds.Select(id => (Name: id, Type: Type.GetTypeFromProgID(id)))
            .Append(("CLSID " + ApprenticeClsid, Type.GetTypeFromCLSID(ApprenticeClsid)));
        foreach (var (name, type) in types)
        {
            if (type is null)
            {
                errors.Add($"{name}: не зарегистрирован");
                continue;
            }
            try
            {
                var server = Activator.CreateInstance(type)!;
                Console.WriteLine($"Apprentice создан через {name}.");
                reason = null;
                return new Apprentice(server);
            }
            catch (Exception ex)
            {
                errors.Add($"{name}: {ex.Message}");
            }
        }
        reason = string.Join("; ", errors) + " — нужен установленный Inventor или Inventor View";
        return null;
    }

    /// <summary>
    /// Ссылки документа. У потерянной ссылки полного пути может не быть — имя берётся из относительного
    /// или логического имени: поиск всё равно по имени.
    /// </summary>
    public IReadOnlyList<DocumentReference> Read(string path)
    {
        dynamic? document = null;
        try
        {
            document = _server!.Open(path);
            return DocumentReferences.Read((object)document);
        }
        finally
        {
            if (document is not null)
            {
                try
                {
                    document.Close();
                }
                catch (COMException)
                {
                }
                Marshal.ReleaseComObject(document);
            }
        }
    }

    public void Dispose()
    {
        if (_server is not null)
        {
            Marshal.ReleaseComObject(_server);
            _server = null;
        }
    }
}

/// <summary>Вывод сразу в окно и в файл журнала.</summary>
internal sealed class TeeWriter(TextWriter console, TextWriter file) : TextWriter
{
    public override Encoding Encoding => console.Encoding;
    public override void Write(char value) { console.Write(value); file.Write(value); }
    public override void Write(string? value) { console.Write(value); file.Write(value); }
    public override void WriteLine(string? value) { console.WriteLine(value); file.WriteLine(value); }
}
