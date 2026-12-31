namespace AIWorkspace.App.Base;

/// <summary>
/// Marks a class as a part of spaice: there is one of it, made when it is first needed. It is found when the app starts
/// (see <see cref="Spaice"/>), so nothing lists the parts. A part names the parts it uses as parameters of its constructor.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class PartAttribute : Attribute;
