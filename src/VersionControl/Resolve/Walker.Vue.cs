namespace VersionControl.Resolve;

/// <summary>What Vue's own functions give: ref(order) holds an order, computed(() => …) what the function returns.</summary>
internal sealed partial class Walker
{
    private static readonly HashSet<string> RefTypes = new("Ref ShallowRef ComputedRef WritableComputedRef ModelRef MaybeRef MaybeRefOrGetter TemplateRef ToRef".Split(' '), StringComparer.Ordinal);
    private static readonly HashSet<string> VueCalls = new("ref shallowRef computed reactive shallowReactive readonly shallowReadonly toRef toRefs toRaw markRaw unref toValue inject defineProps withDefaults defineModel defineEmits storeToRefs defineStore useTemplateRef computedAsync asyncComputed computedEager".Split(' '), StringComparer.Ordinal);

    private bool IsRef(Ty? type) => type is { Of.Length: 0, Args.Length: > 0, Name: { } name } && RefTypes.Contains(name) && Project.HasVue;

    private Ty? Unref(Ty? type) => IsRef(type) ? type!.Args[0]?.Instance : type;

    private Ty? VueGives(string name, List<Argument> args, Ty?[] typeArgs)
    {
        if (!VueCalls.Contains(name)) return null;
        var first = args.Count > 0 ? args[0].Type : null;
        static Ty Ref(Ty? held) => Ty.Named("Ref", held?.Instance);
        switch (name)
        {
            case "ref" or "shallowRef" or "toRef" or "useTemplateRef" or "defineModel":
                if (typeArgs.Length > 0) return Ref(typeArgs[0]);
                return name is "defineModel" or "useTemplateRef" || args.Count > 1 ? Ref(null) : first is { Name: "()", Result: { } got } ? Ref(got) : IsRef(first) ? first! : Ref(first);
            case "computed" or "computedAsync" or "asyncComputed" or "computedEager":
                return typeArgs.Length > 0 ? Ref(typeArgs[0]) : Ref(first is { Name: "()" } ? first.Result : null);
            case "reactive" or "shallowReactive" or "readonly" or "shallowReadonly" or "toRaw" or "markRaw" or "toRefs" or "storeToRefs":
                return typeArgs.Length > 0 && typeArgs[0] != null ? typeArgs[0] : first?.Instance ?? Ty.Outside;
            case "unref" or "toValue": return first is { Name: "()", Result: { } made } ? made : Unref(first) ?? Ty.Outside;
            case "inject": return typeArgs.Length > 0 && typeArgs[0] != null ? typeArgs[0] : first is { Of.Length: 0, Name: "InjectionKey", Args: [{ } held] } ? held : args.Count > 1 ? args[1].Type ?? Ty.Outside : Ty.Outside;
            case "defineProps":
                return typeArgs.Length > 0 && typeArgs[0] != null ? typeArgs[0] : File.Page?.Symbol is { } own && Project.PropsType(own) is { } props ? props : Ty.Outside;
            case "withDefaults": return first ?? Ty.Outside;
            case "defineStore": return new Ty { Name = "()", Result = args.Count > 0 && args[^1].Type is { } store ? store.Name == "()" ? store.Result : store.Of.Length > 0 ? store : null : null };
            default: return Ty.Outside;
        }
    }
}
