using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Godot.SourceGenerators
{
    [Generator]
    public class GodotPluginsInitializerGenerator : ISourceGenerator
    {
        /// <summary>
        /// Key of the <see cref="System.Reflection.AssemblyMetadataAttribute"/> that marks the assembly
        /// of a Godot C# sub-project. Must be kept in sync with GodotPlugins.
        /// </summary>
        internal const string SubProjectMetadataKey = "GodotSubProject";

        public void Initialize(GeneratorInitializationContext context)
        {
        }

        public void Execute(GeneratorExecutionContext context)
        {
            if (context.IsGodotToolsProject() || context.AreGodotSourceGeneratorsDisabled())
                return;

            if (context.IsGodotSubProject())
            {
                // Sub-projects are not the entry point of the game. Instead, their assembly is marked so the
                // main project can find and register their scripts when the game is exported.
                context.AddSource("GodotSubProject.generated",
                    SourceText.From(
                        $"[assembly: global::System.Reflection.AssemblyMetadata(\"{SubProjectMetadataKey}\", \"true\")]\n",
                        Encoding.UTF8));
                return;
            }

            if (context.IsGodotSourceGeneratorDisabled("GodotPluginsInitializer"))
                return;

            var subProjectLookups = new StringBuilder();

            foreach (string assemblyExpression in GetReferencedSubProjectAssemblyExpressions(context.Compilation))
            {
                subProjectLookups.Append("                ScriptManagerBridge.LookupScriptsInAssembly(");
                subProjectLookups.Append(assemblyExpression);
                subProjectLookups.Append(");\n");
            }

            string source =
                @"using System;
using System.Runtime.InteropServices;
using Godot.Bridge;
using Godot.NativeInterop;

namespace GodotPlugins.Game
{
    internal static partial class Main
    {
        [UnmanagedCallersOnly(EntryPoint = ""godotsharp_game_main_init"")]
        private static godot_bool InitializeFromGameProject(IntPtr godotDllHandle, IntPtr outManagedCallbacks,
            IntPtr unmanagedCallbacks, int unmanagedCallbacksSize)
        {
            try
            {
                NativeFuncs.Initialize(unmanagedCallbacks, unmanagedCallbacksSize);

                Marshaling.Initialize();

                DllImportResolver dllImportResolver = new GodotDllImportResolver(godotDllHandle).OnResolveDllImport;

                var coreApiAssembly = typeof(global::Godot.GodotObject).Assembly;

                NativeLibrary.SetDllImportResolver(coreApiAssembly, dllImportResolver);

                ManagedCallbacks.Create(outManagedCallbacks);

                ScriptManagerBridge.LookupScriptsInAssembly(typeof(global::GodotPlugins.Game.Main).Assembly);
" + subProjectLookups + @"
                return godot_bool.True;
            }
            catch (Exception e)
            {
                global::System.Console.Error.WriteLine(e);
                return false.ToGodotBool();
            }
        }
    }
}
";

            context.AddSource("GodotPlugins.Game.generated",
                SourceText.From(source, Encoding.UTF8));
        }

        /// <summary>
        /// Returns expressions that evaluate to the assemblies of the Godot C# sub-projects referenced
        /// (directly or transitively) by the project being compiled.
        /// </summary>
        private static IEnumerable<string> GetReferencedSubProjectAssemblyExpressions(Compilation compilation)
        {
            foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols
                         .OrderBy(a => a.Name, System.StringComparer.Ordinal))
            {
                if (!IsGodotSubProjectAssembly(assembly))
                    continue;

                // Prefer 'typeof(T).Assembly' with an accessible type, as it's resilient to trimming and NativeAOT.
                var accessibleType = GetAccessibleType(compilation, assembly);

                if (accessibleType != null)
                {
                    string typeName = accessibleType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat
                        .WithGenericsOptions(SymbolDisplayGenericsOptions.None));
                    if (accessibleType.IsGenericType)
                        typeName += $"<{new string(',', accessibleType.TypeParameters.Length - 1)}>";
                    yield return $"typeof({typeName}).Assembly";
                }
                else
                {
                    yield return
                        $"global::System.Reflection.Assembly.Load(new global::System.Reflection.AssemblyName(\"{assembly.Identity.Name}\"))";
                }
            }
        }

        private static bool IsGodotSubProjectAssembly(IAssemblySymbol assembly)
        {
            foreach (var attr in assembly.GetAttributes())
            {
                if (attr.AttributeClass?.ToDisplayString() != "System.Reflection.AssemblyMetadataAttribute")
                    continue;

                if (attr.ConstructorArguments.Length == 2 &&
                    attr.ConstructorArguments[0].Value is string key && key == SubProjectMetadataKey)
                {
                    return true;
                }
            }

            return false;
        }

        private static INamedTypeSymbol? GetAccessibleType(Compilation compilation, IAssemblySymbol assembly)
        {
            INamedTypeSymbol? genericCandidate = null;

            // First, try the script types listed by the assembly itself.
            foreach (var attr in assembly.GetAttributes())
            {
                if (attr.AttributeClass?.ToDisplayString() != GodotClasses.AssemblyHasScriptsAttr)
                    continue;

                if (attr.ConstructorArguments.Length != 1 ||
                    attr.ConstructorArguments[0].Kind != TypedConstantKind.Array)
                    continue;

                foreach (var typeConstant in attr.ConstructorArguments[0].Values)
                {
                    if (typeConstant.Value is not INamedTypeSymbol type)
                        continue;

                    var definition = type.OriginalDefinition;

                    if (!compilation.IsSymbolAccessibleWithin(definition, compilation.Assembly))
                        continue;

                    if (!definition.IsGenericType)
                        return definition;

                    genericCandidate ??= definition;
                }
            }

            if (genericCandidate != null)
                return genericCandidate;

            // Otherwise, any accessible non-generic top-level type will do.
            var namespaces = new Stack<INamespaceSymbol>();
            namespaces.Push(assembly.GlobalNamespace);

            while (namespaces.Count > 0)
            {
                var ns = namespaces.Pop();

                foreach (var type in ns.GetTypeMembers())
                {
                    if (!type.IsGenericType && compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
                        return type;
                }

                foreach (var childNs in ns.GetNamespaceMembers())
                    namespaces.Push(childNs);
            }

            return null;
        }
    }
}
