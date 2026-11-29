using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

using Microsoft.CodeAnalysis;

namespace RestFetch.SourceGenerator;

[Generator(LanguageNames.CSharp)]
public sealed class RestFetchSourceGenerator: IIncrementalGenerator {
	private static readonly string[] s_embeddedAttributeResources = [
		"RestFetch.AfterResponseAttribute.cs",
		"RestFetch.AllowAnyStatusCodeAttribute.cs",
		"RestFetch.BaseAddressAttribute.cs",
		"RestFetch.BeforeSendAttribute.cs",
		"RestFetch.BodyAttribute.cs",
		"RestFetch.ExceptionFactoryAttribute.cs",
		"RestFetch.HeaderAttribute.cs",
		"RestFetch.HttpClientProxyAttribute.cs",
		"RestFetch.HttpMethodAttribute.cs",
		"RestFetch.IdGeneratorAttribute.cs",
		"RestFetch.MetadataAttribute.cs",
		"RestFetch.OnErrorAttribute.cs",
		"RestFetch.OnSseEventErrorAttribute.cs",
		"RestFetch.OnSuccessAttribute.cs",
		"RestFetch.ParamAttribute.cs",
		"RestFetch.QueryAttribute.cs",
		"RestFetch.ResponseAttribute.cs",
		"RestFetch.RetryAttribute.cs",
		"RestFetch.TimeoutAttribute.cs"
	];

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
			var assembly = typeof(RestFetchSourceGenerator).Assembly;
			foreach (var resourceName in s_embeddedAttributeResources) {
				using var stream = assembly.GetManifestResourceStream(resourceName);
				if (stream is null) {
					continue;
				}
				using var reader = new StreamReader(stream);
				ctx.AddSource(resourceName, reader.ReadToEnd());
			}
		});

		var allGroups = context.SyntaxProvider
			.CreateSyntaxProvider(
				predicate: static (node, _) => ModelExtractor.IsCandidateType(node),
				transform: static (ctx, ct) => ModelExtractor.Extract(ctx, ct))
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
			if (s_descriptors.TryGetValue(diag.Id, out var descriptor)) {
				var location = diag.Location?.ToLocation() ?? Location.None;
				var args = new object[diag.Args.Length];
				for (var i = 0; i < diag.Args.Length; ++i) {
					args[i] = diag.Args[i];
				}
				spc.ReportDiagnostic(Diagnostic.Create(descriptor, location, args));
				if (descriptor.DefaultSeverity == DiagnosticSeverity.Error) {
					hasError = true;
				}
			}
		}

		if (hasError) {
			return;
		}

		var source = ApiGroupScaffoldingEmitter.Emit(group);
		spc.AddSource(group.HintName, source);
	}
}
