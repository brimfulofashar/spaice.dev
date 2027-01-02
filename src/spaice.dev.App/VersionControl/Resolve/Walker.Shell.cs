using VersionControl.Syntax;

namespace VersionControl.Resolve;

/// <summary>PowerShell's pipes and tables, and the words a shell hands to its commands.</summary>
internal sealed partial class Walker
{
    /// <summary>What $_ stands for in the block a pipe ends in.</summary>
    private Ty? _flow;

    private bool IsPowerShell => _r.Commands && _r.TypeBrackets;

    private static readonly HashSet<string> KeepsFlow = new("Where-Object where ? Sort-Object sort Select-Object select Tee-Object tee Get-Unique Get-Random Out-Host Write-Output echo".Split(' '), StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> MakesFlow = new("ForEach-Object foreach %".Split(' '), StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ReadsFlow = new("Group-Object group Measure-Object measure Out-Null Out-File Out-String Format-Table ft Format-List fl ConvertTo-Json Export-Csv ConvertTo-Csv ConvertTo-Html".Split(' '), StringComparer.OrdinalIgnoreCase);

    /// <summary>$orders | Where-Object { $_.Paid } | ForEach-Object { $_.Total }: reads what stands between two pipes, and says what comes out of it.</summary>
    private int Pipe(int i, int end, Ty? from, out Ty? type)
    {
        type = null;
        var command = i < end && (_t[i].Kind == TokKind.Word && !_t[i].Var || _t[i].Text is "%" or "?") ? _t[i].Text : null;
        var (keeps, makes) = (command != null && KeepsFlow.Contains(command), command != null && MakesFlow.Contains(command));
        var each = from is { Of.Length: 0, Result: null } ? from.Each ?? from.Element : from;
        var outer = _flow;
        _flow = each?.Instance;
        if (!keeps && !makes && (command == null || !ReadsFlow.Contains(command)))
        {
            var past = Expression(i, end, out type);
            _flow = outer;
            return past;
        }
        Ty? made = null;
        var plain = true; // a word that stands for a property: Sort-Object Total
        var k = i + 1;
        while (k < end && !_t[k].NewLine && _t[k].Kind is not (TokKind.End or TokKind.Close) && !_t[k].Is("|"))
        {
            if (_t[k].Is("{") && Close(k, end) is > 0 and var close)
            {
                var saved = Save();
                _last = null;
                Block(k + 1, close);
                made = _last;
                Restore(saved);
                k = close + 1;
                continue;
            }
            if (_t[k].Kind == TokKind.Punct && _t[k].Text.Length > 1 && _t[k].Text[0] == '-') { plain = _t[k].Text.Equals("-Property", StringComparison.OrdinalIgnoreCase) || _t[k].Text.Equals("-ExpandProperty", StringComparison.OrdinalIgnoreCase) || _t[k].Text.Equals("-MemberName", StringComparison.OrdinalIgnoreCase); k++; continue; }
            if (_t[k].Is(",")) { k++; continue; }
            if (_t[k].Kind == TokKind.Word && !_t[k].Var)
            {
                if (plain && each is { InProject: true } && Find(each, _t[k].Text) is { Count: > 0 } hits)
                {
                    foreach (var (s, via) in hits) { Use(s, _t[k].Line, !each.Soft, "member of the value's type", k); made = Ty.Merge(made, TypeOf(s, via)); }
                    if (_t[k - 1].Text.Equals("-ExpandProperty", StringComparison.OrdinalIgnoreCase)) makes = true;
                }
                else if (each is { Foreign: true }) Settle(_t, k);
                k++;
                continue;
            }
            k = Math.Max(k + 1, Expression(k, end, out _));
        }
        type = makes ? made == null ? null : Ty.Named("[]", made.Result != null ? made.Result : made.Name == "[]" ? made.Element : made.Instance) : keeps ? from : Ty.Outside;
        _flow = outer;
        return k;
    }

    /// <summary>@{ First = $order; Second = 2 }: a table whose entries are known by name.</summary>
    private Ty? Entries(int i, int close)
    {
        var (held, names) = (new List<Ty?>(), new List<string?>());
        while (i < close)
        {
            if (_t[i].Kind is TokKind.Word or TokKind.String && i + 1 < close && _t[i + 1].Is("="))
            {
                var name = Project.Unquote(_t[i].Text);
                if (_t[i].Var) { Name(i, close); name = null; }
                else Settle(_t, i);
                i = Math.Max(i + 2, Expression(i + 2, close, out var value));
                held.Add(value?.Instance);
                names.Add(name);
                continue;
            }
            i = _t[i].Kind is TokKind.End or TokKind.Punct ? i + 1 : Math.Max(i + 1, Expression(i, close, out _));
        }
        return held.Count == 0 ? null : Ty.Tuple(held.ToArray(), names.ToArray());
    }

    /// <summary>Runs what it is given, so its words can be functions of the script.</summary>
    private static readonly HashSet<string> Runs = new("trap eval exec command builtin time xargs env sudo nohup timeout watch parallel find type hash unset export alias source . complete bind ssh bash sh zsh coproc run".Split(' '), StringComparer.Ordinal);

    /// <summary>git commit cancel: a word handed to a program is no function of the script.</summary>
    private bool IsWordOfProgram(int i)
    {
        if (_t[i].Var) return false;
        var k = i;
        while (k > 0 && !CommandPosition(k)) k--;
        return k < i && _t[k].Kind == TokKind.Word && !_t[k].Var && !Runs.Contains(_t[k].Text) && !_r.Declare.Contains(_t[k].Text) && Project.Lookup(File, Unit, Self, _t[k].Text, false) is null or { Symbols.Count: 0 };
    }

    /// <summary>local first second=2, read -r first second: the names a shell's own command fills.</summary>
    private int Names(int i, int end)
    {
        var reads = _t[i].Is("read");
        for (i++; i < end && !_t[i].NewLine && _t[i].Kind is not (TokKind.End or TokKind.Close);)
        {
            if (_t[i].Kind == TokKind.Word && !_t[i].Var && !_t[i].Adjacent)
            {
                if (File.Declares.Contains(i)) return i;
                Set(_t[i].Text, null);
                Settle(_t, i);
                if (At(i + 1, end, "=") && !reads) { i = Math.Max(i + 2, i + 2 < end && !_t[i + 2].NewLine && _t[i + 2].Adjacent ? Expression(i + 2, end, out _) : i + 2); continue; }
                i++;
                continue;
            }
            if (_t[i].Kind == TokKind.Punct && !_t[i].Text.StartsWith('-')) break;
            i = _t[i].Kind is TokKind.String or TokKind.Open ? Math.Max(i + 1, Primary(i, end, out _, null)) : i + 1;
        }
        return i;
    }
}
