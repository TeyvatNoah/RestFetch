using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace RestFetch.SourceGenerator;

[Generator(LanguageNames.CSharp)]
public sealed class RestFetchSourceGenerator: IIncrementalGenerator {
	private static readonly Assembly RestFetchSourceGeneratorAssembly = typeof(RestFetchSourceGenerator).Assembly;

	private static readonly string[] s_embeddedAttributeResources = DiscoverEmbeddedAttributeResources();

	private static string[] DiscoverEmbeddedAttributeResources() {
		var names = RestFetchSourceGeneratorAssembly.GetManifestResourceNames();
		var list = new List<string>(names.Length);
		foreach (var name in names) {
			if (name.StartsWith("RestFetch.", StringComparison.Ordinal)
				&& name.EndsWith("Attribute.cs", StringComparison.Ordinal)) {
				list.Add(name);
			}
		}
		list.Sort(StringComparer.Ordinal);
		return [.. list];
	}

	private static string? ReadFileFromAssembly(Assembly assembly, string fileName, int skipStartLines = 0) {
		using var stream = assembly.GetManifestResourceStream(fileName);
		if (stream is null) {
			return null;
		}

		using var reader = new StreamReader(stream);
		while (skipStartLines-- > 0 && reader.ReadLine() is not null);
		return reader.ReadToEnd();
	}


	private static readonly Dictionary<string, DiagnosticDescriptor> s_descriptors = new(StringComparer.Ordinal) {
		[DiagnosticDescriptors.StructApiGroupNotAllowed.Id] = DiagnosticDescriptors.StructApiGroupNotAllowed,
		[DiagnosticDescriptors.MissingPartialModifier.Id] = DiagnosticDescriptors.MissingPartialModifier,
		[DiagnosticDescriptors.InvalidHeaderUsage.Id] = DiagnosticDescriptors.InvalidHeaderUsage,
		[DiagnosticDescriptors.InvalidMetadataUsage.Id] = DiagnosticDescriptors.InvalidMetadataUsage,
		[DiagnosticDescriptors.InvalidBaseAddress.Id] = DiagnosticDescriptors.InvalidBaseAddress,
		[DiagnosticDescriptors.UnannotatedParameter.Id] = DiagnosticDescriptors.UnannotatedParameter,
		[DiagnosticDescriptors.MultipleCancellationTokens.Id] = DiagnosticDescriptors.MultipleCancellationTokens,
		[DiagnosticDescriptors.RefLikeOrByRefParameterNotSupported.Id] = DiagnosticDescriptors.RefLikeOrByRefParameterNotSupported,
		[DiagnosticDescriptors.MultipleBodyParameters.Id] = DiagnosticDescriptors.MultipleBodyParameters,
		[DiagnosticDescriptors.InvalidBodyParameter.Id] = DiagnosticDescriptors.InvalidBodyParameter,
		[DiagnosticDescriptors.InvalidParamUsage.Id] = DiagnosticDescriptors.InvalidParamUsage,
		[DiagnosticDescriptors.PathPlaceholderNotFound.Id] = DiagnosticDescriptors.PathPlaceholderNotFound,
		[DiagnosticDescriptors.InvalidQueryAlias.Id] = DiagnosticDescriptors.InvalidQueryAlias,
		[DiagnosticDescriptors.DuplicateParamAlias.Id] = DiagnosticDescriptors.DuplicateParamAlias,
		[DiagnosticDescriptors.InvalidQuerySerializer.Id] = DiagnosticDescriptors.InvalidQuerySerializer,
		[DiagnosticDescriptors.InvalidBodySerializer.Id] = DiagnosticDescriptors.InvalidBodySerializer,
		[DiagnosticDescriptors.UnsupportedReturnType.Id] = DiagnosticDescriptors.UnsupportedReturnType,
		[DiagnosticDescriptors.InvalidResponseDeserializer.Id] = DiagnosticDescriptors.InvalidResponseDeserializer,
		[DiagnosticDescriptors.InvalidJsonContext.Id] = DiagnosticDescriptors.InvalidJsonContext,
		[DiagnosticDescriptors.InvalidRetryPredicate.Id] = DiagnosticDescriptors.InvalidRetryPredicate,
		[DiagnosticDescriptors.InvalidOnRetry.Id] = DiagnosticDescriptors.InvalidOnRetry,
		[DiagnosticDescriptors.InvalidParamSerializer.Id] = DiagnosticDescriptors.InvalidParamSerializer,
		[DiagnosticDescriptors.InvalidHookContract.Id] = DiagnosticDescriptors.InvalidHookContract,
		[DiagnosticDescriptors.InheritedAttributeConflict.Id] = DiagnosticDescriptors.InheritedAttributeConflict,
		[DiagnosticDescriptors.UnimplementedInterfaceMethod.Id] = DiagnosticDescriptors.UnimplementedInterfaceMethod,
		[DiagnosticDescriptors.CustomResponseRequiresExplicitHandler.Id] = DiagnosticDescriptors.CustomResponseRequiresExplicitHandler,
		[DiagnosticDescriptors.OverloadResilienceWarning.Id] = DiagnosticDescriptors.OverloadResilienceWarning,
		[DiagnosticDescriptors.DuplicateAttributeUsage.Id] = DiagnosticDescriptors.DuplicateAttributeUsage,
		[DiagnosticDescriptors.InvalidTimeoutConfiguration.Id] = DiagnosticDescriptors.InvalidTimeoutConfiguration,
		[DiagnosticDescriptors.TimeoutRetryBudgetWarning.Id] = DiagnosticDescriptors.TimeoutRetryBudgetWarning,
		[DiagnosticDescriptors.InvalidRetryConfiguration.Id] = DiagnosticDescriptors.InvalidRetryConfiguration,
		[DiagnosticDescriptors.MissingJsonContextInfo.Id] = DiagnosticDescriptors.MissingJsonContextInfo
	};

	public void Initialize(IncrementalGeneratorInitializationContext context) {
		context.RegisterPostInitializationOutput(static ctx => {
			ctx.AddEmbeddedAttributeDefinition();
			foreach (var resourceName in s_embeddedAttributeResources) {
				var fileContent = ReadFileFromAssembly(RestFetchSourceGeneratorAssembly, resourceName);
				if (fileContent is null) {
					continue;
				}
				ctx.AddSource(resourceName, SourceText.From(fileContent, Encoding.UTF8));
			}
		});

		var allGroups = context.SyntaxProvider
			.CreateSyntaxProvider(
				predicate: ModelExtractor.IsCandidateType,
				transform: ModelExtractor.Extract)
			.Where(static m => m is not null)
			.Select(static (m, _) => m!);

		// 为 partial interface 生成嵌套 Impl 类(暴露新类型, 必须用 RegisterSourceOutput)
		var interfaceGroups = allGroups.Where(static g => g.IsInterface);
		context.RegisterSourceOutput(interfaceGroups, static (spc, group) => EmitGroup(spc, group));

		// 为 partial class 生成实现代码(仅补充已有类型的实现, 使用 RegisterImplementationSourceOutput)
		var classGroups = allGroups.Where(static g => !g.IsInterface);
		context.RegisterImplementationSourceOutput(classGroups, static (spc, group) => EmitGroup(spc, group));
	}

	private static void EmitGroup(SourceProductionContext spc, ApiGroupModel group) {
		var hasError = false;
		foreach (var diag in group.Diagnostics) {
			var location = diag.Location?.ToLocation() ?? Location.None;
			if (s_descriptors.TryGetValue(diag.Id, out var descriptor)) {
				var args = new object[diag.Args.Length];
				for (var i = 0; i < diag.Args.Length; ++i) {
					args[i] = diag.Args[i];
				}
				spc.ReportDiagnostic(Diagnostic.Create(descriptor, location, args));
				if (descriptor.DefaultSeverity == DiagnosticSeverity.Error) {
					hasError = true;
				}
			} else {
				var detail = diag.Args.Length > 0 ? string.Join(", ", diag.Args) : "(no details)";
				spc.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.UnregisteredDiagnostic, location, diag.Id, detail));
				hasError = true;
			}
		}

		if (hasError) {
			return;
		}

		var source = ApiGroupScaffoldingEmitter.Emit(group);
		spc.AddSource(group.HintName, SourceText.From(source, Encoding.UTF8));
	}
}
