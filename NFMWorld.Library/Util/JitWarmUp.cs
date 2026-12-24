using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace NFMWorldLibrary.Util;

/// <summary>Compiles a type's methods ahead of use, so their first call does not stutter.</summary>
internal static class JitWarmUp
{
    private const BindingFlags Declared = BindingFlags.Instance
                                          | BindingFlags.Static
                                          | BindingFlags.Public
                                          | BindingFlags.NonPublic
                                          | BindingFlags.DeclaredOnly;

    public static void Prepare(
        [DynamicallyAccessedMembers(
            DynamicallyAccessedMemberTypes.PublicMethods
            | DynamicallyAccessedMemberTypes.NonPublicMethods
            | DynamicallyAccessedMemberTypes.PublicConstructors
            | DynamicallyAccessedMemberTypes.NonPublicConstructors
        )]
        Type type
    )
    {
        // The browser build runs precompiled or interpreted code; there is nothing to warm.
        if (!RuntimeFeature.IsDynamicCodeCompiled || OperatingSystem.IsBrowser() || type.ContainsGenericParameters)
            return;

        foreach (var method in type.GetMethods(Declared).Concat<MethodBase>(type.GetConstructors(Declared)))
            if (!method.IsAbstract && !method.ContainsGenericParameters)
                RuntimeHelpers.PrepareMethod(method.MethodHandle);
    }
}
