namespace BluettiWatcher.PowerMode;

/// <summary>The command line of power-mode.ps1 (and power-mode-end.ps1's four names), bound the way PowerShell bound it.</summary>
internal sealed class PmArgs
{
    public string Action { get; set; } = "";
    public string Value { get; set; } = "";
    public string Path { get; set; } = "";
    public string Until { get; set; } = "";
    public string For { get; set; } = "";
    public string TaskUntil { get; set; } = "";
    public string Source { get; set; } = "manual";
    public string Soc { get; set; } = "";
    public string Level { get; set; } = "";
    public string Mains { get; set; } = "";
    public string HibernateAt { get; set; } = "";
    public bool Adopt { get; set; }
    public string ReturnPlan { get; set; } = "";
    public string RestoreWatts { get; set; } = "";
    public string? FlagFile { get; set; }
    public string? Mutex { get; set; }
    public string? TaskPrefix { get; set; }
    public string? ExtraReaders { get; set; }

    // power-mode.ps1's original parameters: any prefix of one that no other shares binds to it, as the script did.
    private static readonly string[] Names =
        ["Path", "Until", "For", "TaskUntil", "Source", "Soc", "Level", "Mains", "HibernateAt", "Adopt", "ReturnPlan", "Value", "RestoreWatts", "Action"];

    // The end task's command-line names (power-mode-end.ps1). A prefix that a name above starts with is that
    // name's, so -F, -M and -T stay -For, -Mains and -TaskUntil; these bind exactly, or by a prefix no name above starts with.
    private static readonly string[] EndNames = ["FlagFile", "Mutex", "TaskPrefix", "ExtraReaders"];

    private static bool LooksLikeName(string a) => a.Length > 1 && a[0] == '-' && (char.IsLetter(a[1]) || a[1] == '_');

    /// <summary>Binds <paramref name="args"/>: names without case, a unique prefix, <c>-Name:value</c>, Action and Value by position. Throws on a bad line.</summary>
    public static PmArgs Parse(IReadOnlyList<string> args)
    {
        var a = new PmArgs();
        int position = 0;
        int i = 0;
        while (i < args.Count)
        {
            string token = args[i];
            if (!LooksLikeName(token)) position = a.BindPositional(token, position);
            else i += a.BindNamed(token, args, i, ref position);
            i++;
        }
        return a;
    }

    /// <summary>Action, then Value, by position · the next position.</summary>
    private int BindPositional(string token, int position)
    {
        if (position == 0) Action = token;
        else if (position == 1) Value = token;
        else throw new ArgumentException($"A positional parameter cannot be found that accepts argument '{token}'.");
        return position + 1;
    }

    /// <summary>A named argument at <paramref name="i"/> · how many of the arguments after it were its value (0 or 1).</summary>
    private int BindNamed(string token, IReadOnlyList<string> args, int i, ref int position)
    {
        string name = token[1..];
        string? inline = null;
        int colon = name.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0) { inline = name[(colon + 1)..]; name = name[..colon]; }
        string param = Resolve(name);
        if (string.Equals(param, "Adopt", StringComparison.Ordinal)) return BindAdopt(param, inline, args, i);
        string value;
        int taken = 0;
        // `-Name:` then the value as the next argument is how PowerShell hands `-Name:value` on in $args.
        if (inline is { Length: > 0 } || (inline is not null && i + 1 >= args.Count)) value = inline;
        else if (i + 1 < args.Count && !LooksLikeName(args[i + 1])) { value = args[i + 1]; taken = 1; }
        else throw new ArgumentException($"Missing an argument for parameter '{param}'. Specify a parameter of type 'System.String' and try again.");
        Set(param, value);
        if (string.Equals(param, "Action", StringComparison.Ordinal)) position = Math.Max(position, 1);
        if (string.Equals(param, "Value", StringComparison.Ordinal)) position = Math.Max(position, 2);
        return taken;
    }

    /// <summary>
    /// The switch: `-Adopt` = on; `-Adopt:$false` arrives as one argument from -File, as `-Adopt:` then `False` from a host
    /// call · how many of the arguments after <paramref name="i"/> were its value (0 or 1).
    /// </summary>
    private int BindAdopt(string param, string? inline, IReadOnlyList<string> args, int i)
    {
        if (inline is null) Adopt = true;
        else if (inline.Length > 0) Adopt = SwitchValue(inline) ?? throw BadSwitch(param, inline);
        else if (i + 1 < args.Count && SwitchValue(args[i + 1]) is { } next) { Adopt = next; return 1; }
        else throw new ArgumentException($"Missing an argument for parameter '{param}'. Specify a parameter of type 'System.Management.Automation.SwitchParameter' and try again.");
        return 0;
    }

    private static bool? SwitchValue(string text) => text.ToLowerInvariant() switch
    {
        "$true" or "true" or "1" => true,
        "$false" or "false" or "0" => false,
        _ => null,
    };

    private static ArgumentException BadSwitch(string param, string value) =>
        new($"Cannot process argument transformation on parameter '{param}'. Cannot convert value \"{value}\" to type \"System.Management.Automation.SwitchParameter\". Boolean parameters accept only Boolean values and numbers, such as $True, $False, 1 or 0.");

    private static string Resolve(string name)
    {
        var exact = Names.Concat(EndNames).FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;
        // The original names first: a later name never takes an abbreviation an original one had.
        foreach (var set in new[] { Names, EndNames })
        {
            var prefixed = set.Where(n => n.StartsWith(name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (prefixed.Count == 1) return prefixed[0];
            if (prefixed.Count > 1) throw new ArgumentException($"Parameter cannot be processed because the parameter name '{name}' is ambiguous. Possible matches include: {string.Join(' ', prefixed.Select(p => "-" + p))}.");
        }
        throw new ArgumentException($"A parameter cannot be found that matches parameter name '{name}'.");
    }

    private void Set(string param, string value)
    {
        switch (param)
        {
            case "Path": Path = value; break;
            case "Until": Until = value; break;
            case "For": For = value; break;
            case "TaskUntil": TaskUntil = value; break;
            case "Source": Source = value; break;
            case "Soc": Soc = value; break;
            case "Level": Level = value; break;
            case "Mains": Mains = value; break;
            case "HibernateAt": HibernateAt = value; break;
            case "ReturnPlan": ReturnPlan = value; break;
            case "Value": Value = value; break;
            case "RestoreWatts": RestoreWatts = value; break;
            case "Action": Action = value; break;
            case "FlagFile": FlagFile = value; break;
            case "Mutex": Mutex = value; break;
            case "TaskPrefix": TaskPrefix = value; break;
            default: ExtraReaders = value; break;
        }
    }
}
