using System.Text;

namespace BomProbe;

/// <summary>
/// Шаг П0 (docs/PRODUCTS.md): что можно прочитать из спецификации (BOM) сборки через Apprentice.
/// Для каждой сборки пишет отчёт: состояние видов BOM, попытка включить их без сохранения, строки видов
/// «Структурированная» и «Только детали», обход вхождений с учётом типа BOM и сравнение количеств.
/// Файлы не сохраняются и не меняются. Каждое обращение к API защищено: ошибка попадает в отчёт.
/// </summary>
internal static class Program
{
    [STAThread] // Apprentice — COM в однопоточном апартаменте
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var paths = args.Where(a => !string.IsNullOrWhiteSpace(a)).ToList();
        if (paths.Count == 0)
        {
            Console.WriteLine("Пробное чтение BOM (PdmLite, шаг П0). Файлы не меняются.");
            Console.Write("Путь к сборке .iam (можно перетащить файл в это окно): ");
            var line = Console.ReadLine()?.Trim().Trim('"');
            if (!string.IsNullOrWhiteSpace(line)) paths.Add(line);
        }
        if (paths.Count == 0) return Finish(1, "Не указана сборка.");

        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PdmLite", "logs");
        Directory.CreateDirectory(folder);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var reportPath = Path.Combine(folder, $"bom-probe-{stamp}.txt");
        var report = new Report();
        report.Line($"PdmLite BomProbe (шаг П0), {DateTime.Now:yyyy-MM-dd HH:mm:ss}, Windows {Environment.OSVersion.Version}");

        var apprentice = ApprenticeServer.Start(report);
        if (apprentice is null)
        {
            File.WriteAllText(reportPath, report.ToString(), Encoding.UTF8);
            return Finish(2, $"Apprentice не запустился. Отчёт: {reportPath}");
        }

        foreach (var path in paths)
        {
            report.Line();
            report.Line(new string('=', 100));
            try { Probe.Run(apprentice, Path.GetFullPath(path.Trim('"')), report); }
            catch (Exception ex) { report.Line($"!!! Необработанная ошибка: {ex}"); }
        }

        File.WriteAllText(reportPath, report.ToString(), Encoding.UTF8);
        return Finish(0, $"Готово. Отчёт: {reportPath}\nПришлите этот файл.");
    }

    private static int Finish(int code, string message)
    {
        Console.WriteLine();
        Console.WriteLine(message);
        if (!Console.IsInputRedirected)
        {
            Console.WriteLine("Нажмите Enter, чтобы закрыть окно.");
            Console.ReadLine();
        }
        return code;
    }
}

/// <summary>Текст отчёта: печатается в консоль и собирается для файла.</summary>
internal sealed class Report
{
    private readonly StringBuilder _text = new();

    public void Line(string text = "", int indent = 0)
    {
        var line = new string(' ', indent * 2) + text;
        Console.WriteLine(line);
        _text.AppendLine(line);
    }

    public override string ToString() => _text.ToString();
}

/// <summary>Запуск Apprentice через COM, как в CollectComponents.</summary>
internal static class ApprenticeServer
{
    private static readonly string[] ProgIds = ["Inventor.ApprenticeServer", "Inventor.ApprenticeServerComponent"];
    private static readonly Guid ApprenticeClsid = new("C343ED84-A129-11D3-B799-0060B0F159EF");

    public static dynamic? Start(Report report)
    {
        var types = ProgIds.Select(id => (Name: id, Type: Type.GetTypeFromProgID(id)))
            .Append(("CLSID " + ApprenticeClsid, Type.GetTypeFromCLSID(ApprenticeClsid)));
        foreach (var (name, type) in types)
        {
            if (type is null) { report.Line($"Apprentice {name}: не зарегистрирован"); continue; }
            try
            {
                dynamic server = Activator.CreateInstance(type)!;
                report.Line($"Apprentice создан через {name}");
                report.Line($"Версия Apprentice: {Safe.Text(() => server.SoftwareVersion.DisplayVersion)}");
                return server;
            }
            catch (Exception ex) { report.Line($"Apprentice {name}: {ex.GetType().Name}: {ex.Message}"); }
        }
        report.Line("Не найден Inventor или Inventor View (Apprentice Server).");
        return null;
    }
}

/// <summary>Обращения к COM, которые не роняют пробник: ошибка становится текстом отчёта.</summary>
internal static class Safe
{
    public static string Text(Func<object?> read)
    {
        try { return read()?.ToString() ?? "(null)"; }
        catch (Exception ex) { return $"⚠ {Error(ex)}"; }
    }

    public static object? Value(Func<object?> read, out string? error)
    {
        try { error = null; return read(); }
        catch (Exception ex) { error = Error(ex); return null; }
    }

    public static string Error(Exception ex) => $"{ex.GetType().Name}: {ex.Message.Trim()}";

    /// <summary>Элементы COM-коллекции с 1: сначала индексатор, затем Item(i).</summary>
    public static IEnumerable<object> Items(object? collection, Report report, int indent, string what)
    {
        if (collection is null) yield break;
        dynamic items = collection;
        var count = Value(() => (int)items.Count, out var countError) as int? ?? -1;
        if (count < 0) { report.Line($"⚠ {what}: Count не прочитан ({countError})", indent); yield break; }
        for (var i = 1; i <= count; i++)
        {
            string? itemError = null;
            var item = Value(() => items[i], out var indexError) ?? Value(() => items.Item(i), out itemError);
            if (item is null) { report.Line($"⚠ {what}[{i}] не прочитан: индексатор — {indexError}; Item(i) — {itemError}", indent); continue; }
            yield return item;
        }
    }
}

/// <summary>Известные значения перечислений Inventor API — для читаемости. В отчёт пишется и само число.</summary>
internal static class Names
{
    private static readonly Dictionary<int, string> Bom = new()
    {
        [51969] = "по умолчанию", [51970] = "обычный", [51971] = "фантом", [51972] = "ссылочный",
        [51973] = "покупной", [51974] = "неразделимый", [51975] = "разный",
    };
    private static readonly Dictionary<int, string> Views = new()
    {
        [62465] = "данные модели", [62466] = "структурированная", [62467] = "только детали",
    };
    private static readonly Dictionary<int, string> Documents = new()
    {
        [12290] = "деталь", [12291] = "сборка", [12292] = "чертёж", [12293] = "презентация",
    };

    public static string BomStructure(object? value) => Name(Bom, value);
    public static string ViewType(object? value) => Name(Views, value);
    public static string DocumentType(object? value) => Name(Documents, value);

    public static int? Int(object? value)
    {
        try { return value is null ? null : Convert.ToInt32(value); }
        catch { return null; }
    }

    private static string Name(Dictionary<int, string> names, object? value) =>
        Int(value) is { } number ? (names.TryGetValue(number, out var name) ? $"{name} ({number})" : $"? ({number})") : $"? ({value ?? "null"})";

    /// <summary>kDefaultBOMStructure: у вхождения — «как у компонента».</summary>
    public const int Default = 51969;
    public const int PartsOnlyView = 62467;
    public const int Phantom = 51971, Reference = 51972, Purchased = 51973, Inseparable = 51974;
    public const int AssemblyDocument = 12291;
}

internal static class Probe
{
    private const int MaxRows = 5000;

    public static void Run(dynamic apprentice, string path, Report report)
    {
        report.Line($"Сборка: {path}");
        if (!File.Exists(path)) { report.Line("⚠ Файл не найден."); return; }

        var document = Safe.Value(() => apprentice.Open(path), out var openError);
        if (document is null) { report.Line($"⚠ Не открылась: {openError}"); return; }
        dynamic doc = document;
        try
        {
            report.Line($"Тип документа: {Names.DocumentType(Safe.Value(() => doc.DocumentType, out _))}");
            report.Line($"Обозначение: {Describe.PartNumber(doc)}; наименование: {Describe.Title(doc)}");
            var definition = Safe.Value(() => doc.ComponentDefinition, out var definitionError);
            if (definition is null) { report.Line($"⚠ ComponentDefinition: {definitionError}"); return; }

            var bom = Safe.Value(() => ((dynamic)definition).BOM, out var bomError);
            Dictionary<string, double>? partsOnly = null;
            if (bom is null) report.Line($"⚠ BOM недоступна: {bomError}");
            else partsOnly = BomViews(bom, report);

            var walked = Occurrences.Walk(definition, report);
            Compare(partsOnly, walked, report);
        }
        finally
        {
            // Ничего не сохраняем: изменения видов BOM остаются только в памяти.
            if (Safe.Value(() => { doc.Close(true); return true; }, out _) is null)
                Safe.Value(() => { doc.Close(); return true; }, out _);
        }
    }

    /// <summary>Состояние видов BOM, попытка их включить и строки каждого вида. Возвращает итог «Только детали» по файлам.</summary>
    private static Dictionary<string, double>? BomViews(object bomObject, Report report)
    {
        dynamic bom = bomObject;
        report.Line();
        report.Line("--- 1. Виды BOM (как сохранены в файле)");
        report.Line($"Структурированная включена: {Safe.Text(() => bom.StructuredViewEnabled)}", 1);
        report.Line($"Структурированная только первый уровень: {Safe.Text(() => bom.StructuredViewFirstLevelOnly)}", 1);
        report.Line($"«Только детали» включена: {Safe.Text(() => bom.PartsOnlyViewEnabled)}", 1);

        report.Line();
        report.Line("--- 2. Попытка включить виды в памяти (файл не сохраняется)");
        Try(report, "StructuredViewEnabled = true", () => bom.StructuredViewEnabled = true);
        Try(report, "StructuredViewFirstLevelOnly = false", () => bom.StructuredViewFirstLevelOnly = false);
        Try(report, "PartsOnlyViewEnabled = true", () => bom.PartsOnlyViewEnabled = true);
        report.Line($"После: структурированная {Safe.Text(() => bom.StructuredViewEnabled)}, " +
                    $"только первый уровень {Safe.Text(() => bom.StructuredViewFirstLevelOnly)}, " +
                    $"«только детали» {Safe.Text(() => bom.PartsOnlyViewEnabled)}", 1);

        report.Line();
        report.Line("--- 3. Строки видов BOM");
        Dictionary<string, double>? partsOnly = null;
        var views = Safe.Value(() => bom.BOMViews, out var viewsError);
        if (views is null) { report.Line($"⚠ BOMViews: {viewsError}", 1); return null; }
        foreach (var viewObject in Safe.Items(views, report, 1, "BOMViews"))
        {
            dynamic view = viewObject;
            var type = Names.Int(Safe.Value(() => view.ViewType, out _));
            var name = Safe.Text(() => view.Name);
            report.Line();
            report.Line($"Вид «{name}», тип {Names.ViewType(type)}", 1);
            var rows = Safe.Value(() => view.BOMRows, out var rowsError);
            if (rows is null) { report.Line($"⚠ BOMRows: {rowsError}", 2); continue; }
            var totals = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var printed = 0;
            Rows(rows, report, 2, totals, ref printed);
            // Номер типа вида взят из документации и может отличаться: узнаём вид и по названию.
            if (type == Names.PartsOnlyView || name.Contains("Только", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Parts Only", StringComparison.OrdinalIgnoreCase))
            {
                partsOnly = totals;
                report.Line($"→ этот вид используется для сравнения в разделе 5", 2);
            }
        }
        return partsOnly;
    }

    private static void Rows(object rows, Report report, int indent, Dictionary<string, double> totals, ref int printed)
    {
        foreach (var rowObject in Safe.Items(rows, report, indent, "BOMRows"))
        {
            if (++printed > MaxRows) { report.Line($"… больше {MaxRows} строк, остальные не выводятся", indent); return; }
            dynamic row = rowObject;
            var definitions = Safe.Value(() => row.ComponentDefinitions, out var definitionsError);
            var first = definitions is null ? null : Safe.Items(definitions, report, indent, "ComponentDefinitions").FirstOrDefault();
            var file = first is null ? $"⚠ {definitionsError ?? "нет определения"}" : Describe.File(first);
            report.Line($"[{Safe.Text(() => row.ItemNumber)}] кол-во {Safe.Text(() => row.ItemQuantity)}, " +
                        $"всего {Safe.Text(() => row.TotalQuantity)}, тип BOM {Names.BomStructure(Safe.Value(() => row.BOMStructure, out _))}, " +
                        $"определений {Safe.Text(() => row.ComponentDefinitions.Count)}, " +
                        $"переопределено кол-во: {Safe.Text(() => row.TotalQuantityOverridden)}", indent);
            if (first is not null)
            {
                report.Line($"{Describe.PartNumber(Describe.Document(first))} | {Describe.Title(Describe.Document(first))} | " +
                            $"Content Center: {Describe.ContentCenter(first)} | ед.: {Describe.Units(first)} | {file}", indent + 1);
                var quantity = Safe.Value(() => row.ItemQuantity, out _);
                if (quantity is not null && double.TryParse(Convert.ToString(quantity, System.Globalization.CultureInfo.InvariantCulture),
                        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number))
                    totals[file] = totals.GetValueOrDefault(file) + number;
            }
            var children = Safe.Value(() => row.ChildRows, out _);
            if (children is not null) Rows(children, report, indent + 1, totals, ref printed);
        }
    }

    private static void Try(Report report, string what, Action action)
    {
        try { action(); report.Line($"{what}: получилось", 1); }
        catch (Exception ex) { report.Line($"{what}: ⚠ {Safe.Error(ex)}", 1); }
    }

    private static void Compare(Dictionary<string, double>? partsOnly, Dictionary<string, double> walked, Report report)
    {
        report.Line();
        report.Line("--- 5. Сравнение: «Только детали» и обход вхождений (количество на сборку)");
        if (partsOnly is null) { report.Line("Вид «Только детали» не прочитан — сравнивать не с чем.", 1); return; }
        var files = partsOnly.Keys.Union(walked.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var differences = 0;
        foreach (var file in files)
        {
            var bom = partsOnly.TryGetValue(file, out var b) ? b : (double?)null;
            var walk = walked.TryGetValue(file, out var w) ? w : (double?)null;
            var same = bom == walk;
            if (!same) differences++;
            report.Line($"{(same ? "  " : "≠ ")}BOM {bom?.ToString() ?? "—"} | обход {walk?.ToString() ?? "—"} | {Path.GetFileName(file)}", 1);
        }
        report.Line($"Итого файлов: {files.Count}, расхождений: {differences}", 1);
    }
}

/// <summary>Сведения о компоненте: файл, обозначение, Content Center, единицы.</summary>
internal static class Describe
{
    public static object? Document(object definition) => Safe.Value(() => ((dynamic)definition).Document, out _);

    public static string File(object definition)
    {
        var document = Document(definition);
        return document is null ? "⚠ документ не прочитан" : Safe.Text(() => ((dynamic)document).FullFileName);
    }

    public static string PartNumber(object? document) => Property(document, "Design Tracking Properties", "Part Number");
    public static string Title(object? document) => Property(document, "Inventor Summary Information", "Title");

    public static string ContentCenter(object definition)
    {
        var member = Safe.Value(() => ((dynamic)definition).IsContentMember, out _);
        if (member is bool flag) return flag ? "да" : "нет";
        var document = Document(definition);
        if (document is null) return "?";
        var sets = Safe.Value(() => ((dynamic)document).PropertySets, out _);
        if (sets is null) return "?";
        var found = Safe.Value(() => ((dynamic)sets)["Content Library Component Properties"], out _) is not null;
        return found ? "да (набор свойств)" : "нет";
    }

    public static string Units(object definition) =>
        $"{Safe.Text(() => ((dynamic)definition).BOMQuantity.BaseUnits)}, на единицу {Safe.Text(() => ((dynamic)definition).BOMQuantity.UnitQuantity)}";

    private static string Property(object? document, string set, string name)
    {
        if (document is null) return "?";
        return Safe.Text(() => ((dynamic)document).PropertySets[set][name].Value);
    }
}

/// <summary>
/// Запасной путь: обход вхождений с учётом типа BOM. Ссылочные не считаются, фантомы раскрываются,
/// покупные и неразделимые сборки считаются целиком, обычные сборки раскрываются до деталей —
/// как в виде «Только детали».
/// </summary>
internal static class Occurrences
{
    public static Dictionary<string, double> Walk(object definition, Report report)
    {
        report.Line();
        report.Line("--- 4. Обход вхождений (ComponentOccurrences) с учётом типа BOM");
        var totals = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var occurrences = Safe.Value(() => ((dynamic)definition).Occurrences, out var error);
        if (occurrences is null) { report.Line($"⚠ Occurrences: {error}", 1); return totals; }
        var printed = 0;
        Visit(occurrences, report, 1, totals, ref printed);
        return totals;
    }

    private static void Visit(object occurrences, Report report, int indent, Dictionary<string, double> totals, ref int printed)
    {
        foreach (var occurrenceObject in Safe.Items(occurrences, report, indent, "Occurrences"))
        {
            if (++printed > 5000) { report.Line("… больше 5000 вхождений, остальные не выводятся", indent); return; }
            dynamic occurrence = occurrenceObject;
            var definition = Safe.Value(() => occurrence.Definition, out var definitionError);
            var document = definition is null ? null : Describe.Document(definition);
            var file = document is null ? $"⚠ {definitionError ?? "документ не прочитан"}" : Safe.Text(() => ((dynamic)document).FullFileName);
            var type = Names.Int(document is null ? null : Safe.Value(() => ((dynamic)document).DocumentType, out _));
            var occurrenceBom = Names.Int(Safe.Value(() => occurrence.BOMStructure, out _));
            var definitionBom = definition is null ? null : Names.Int(Safe.Value(() => ((dynamic)definition).BOMStructure, out _));
            var suppressed = Safe.Value(() => occurrence.Suppressed, out _) as bool? == true;
            var excluded = Safe.Value(() => occurrence.Excluded, out _) as bool? == true;
            // «По умолчанию» у вхождения означает «как у компонента» — тогда решает тип BOM компонента.
            var bom = occurrenceBom is null or Names.Default ? definitionBom : occurrenceBom;
            report.Line($"{Safe.Text(() => occurrence.Name)} | тип BOM вхождения {Names.BomStructure(occurrenceBom)}, " +
                        $"компонента {Names.BomStructure(definitionBom)} | подавлено {suppressed} | исключено {excluded} | " +
                        $"{Names.DocumentType(type)} | {Path.GetFileName(file)}", indent);
            if (suppressed || excluded || bom == Names.Reference) continue;

            var assembly = type == Names.AssemblyDocument;
            if (assembly && bom is not (Names.Purchased or Names.Inseparable))
            {
                var children = Safe.Value(() => occurrence.SubOccurrences, out var childrenError);
                if (children is null) report.Line($"⚠ SubOccurrences: {childrenError}", indent + 1);
                else Visit(children, report, indent + 1, totals, ref printed);
                continue; // обычная сборка и фантом в «Только детали» не входят — только их детали
            }
            if (bom != Names.Phantom) totals[file] = totals.GetValueOrDefault(file) + 1;
        }
    }
}
