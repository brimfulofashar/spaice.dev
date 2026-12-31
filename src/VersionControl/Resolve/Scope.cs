using VersionControl.Syntax;

namespace VersionControl.Resolve;

/// <summary>Where a piece of code stands: its file, unit, enclosing type and function.</summary>
internal class Scope(Project project, CodeFile file, ParsedUnit unit)
{
    public readonly Project Project = project;
    public readonly CodeFile File = file;
    public readonly ParsedUnit Unit = unit;
    public Symbol? Self;
    public Symbol? Function;

    /// <summary>Called for every project symbol a type or expression names; <paramref name="at"/> is the token that names it, or -1.</summary>
    public virtual void Use(Symbol s, int line, bool sure, string why, int at = -1) { }

    /// <summary>The token is certainly no name of the project.</summary>
    public virtual void Settle(Tok[] t, int at) { }

    /// <summary>A name that code around it imported from a value (Scala's import settings._).</summary>
    public virtual List<Symbol>? Imported(string name) => null;

    public bool IsTypeParameter(string name)
    {
        if (Function?.TypeParameters?.Contains(name) == true) return true;
        for (var s = Self; s != null; s = s.Owner) if (s.TypeParameters?.Contains(name) == true) return true;
        return false;
    }

    private Dictionary<string, Ty?>? _bounds;

    /// <summary>What a type parameter is known to be: T : Order has the members of Order.</summary>
    public Ty? BoundOf(string name)
    {
        if ((_bounds ??= new()).TryGetValue(name, out var known)) return known;
        _bounds[name] = null;
        Ty? found = null;
        for (var p = Unit; p != null; p = p.Parent)
            if (File.Rules.Opens.Contains(p.Kind) && File.Ranges.TryGetValue(p, out var header)) found = Ty.Merge(found, Project.HeaderBound(this, header[0].Start, header[0].End, name));
        if (Function != null) found = Ty.Merge(found, Project.BoundOf(Function, name));
        for (var s = Self; s != null; s = s.Owner) found = Ty.Merge(found, Project.BoundOf(s, name));
        return _bounds[name] = found is { Of.Length: > 0 } ? found : null;
    }
}
