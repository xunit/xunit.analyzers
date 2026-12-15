using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Xunit.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public class UseCancellationToken : XunitDiagnosticAnalyzer
{
	public UseCancellationToken() :
		base(Descriptors.X1051_UseCancellationToken)
	{ }

	public override void AnalyzeCompilation(
		CompilationStartAnalysisContext context,
		XunitContext xunitContext)
	{
		Guard.ArgumentNotNull(context);
		Guard.ArgumentNotNull(xunitContext);

		var cancellationTokenType = TypeSymbolFactory.CancellationToken(context.Compilation);
		if (cancellationTokenType is null)
			return;

		var factAndTheoryAttributeTypes = xunitContext.Core.FactAndTheoryAttributeTypes;
		if (factAndTheoryAttributeTypes.Count == 0)
			return;

		// Both caches are scoped to this compilation, including negative results.
		var testMethodCache = new ConcurrentDictionary<(SyntaxTree Tree, TextSpan Span), bool>();
		var overloadCache = new ConcurrentDictionary<IMethodSymbol, ImmutableArray<IMethodSymbol>>(SymbolEqualityComparer.Default);

		var xunitContainerTypes = new[]
		{
			TypeSymbolFactory.Assert(context.Compilation),
			TypeSymbolFactory.Record(context.Compilation),
		}.WhereNotNull().ToImmutableHashSet(SymbolEqualityComparer.Default);

		var attributeUsageAttribute = TypeSymbolFactory.AttributeUsageAttribute(context.Compilation);
		var obsoleteAttribute = TypeSymbolFactory.ObsoleteAttribute(context.Compilation);

		context.RegisterOperationAction(context =>
		{
			if (context.Operation is not IInvocationOperation invocationOperation)
				return;

			var (foundSymbol, lambdaOwner) = invocationOperation.IsInTestMethod(factAndTheoryAttributeTypes, context.CancellationToken, testMethodCache);
			if (!foundSymbol || lambdaOwner is ILocalFunctionOperation or IAnonymousFunctionOperation)
				return;

			// We want to try to catch anything that's a lambda from Assert or Record, but
			// ignore all other lambdas, because we don't want to catch false positives from
			// things like mocking libraries.
			if (lambdaOwner is IInvocationOperation lambdaOwnerInvocation)
				if (!xunitContainerTypes.Contains(lambdaOwnerInvocation.TargetMethod.ContainingType))
					return;

			var invokedMethod = invocationOperation.TargetMethod;
			var parameters = invokedMethod.Parameters;

			IArgumentOperation? argument = null;
			foreach (var parameter in parameters)
				if (SymbolEqualityComparer.Default.Equals(parameter.Type, cancellationTokenType))
				{
					argument = invocationOperation.Arguments.FirstOrDefault(arg => SymbolEqualityComparer.Default.Equals(arg.Parameter, parameter));
					break;
				}

			// The invoked method has the parameter we're looking for
			if (argument is not null)
			{
				// Default parameter value
				if (argument.ArgumentKind == ArgumentKind.DefaultValue)
					Report(context, invocationOperation.Syntax.GetLocation(), argument.Parameter!);

				// Explicit parameter value
				else if (argument.Syntax is ArgumentSyntax argumentSyntax)
				{
					var kind = argumentSyntax.Expression.Kind();
					if (kind is SyntaxKind.DefaultExpression or SyntaxKind.DefaultLiteralExpression)
						Report(context, invocationOperation.Syntax.GetLocation(), argument.Parameter!);
				}
			}
			// Look for an overload with the exact same parameter types + a CancellationToken
			else
			{
				var testClassSymbol = default(INamedTypeSymbol);
				if (context.ContainingSymbol is IMethodSymbol methodSymbol)
					testClassSymbol = methodSymbol.ContainingType;

				if (!overloadCache.TryGetValue(invokedMethod, out var candidates))
					candidates = overloadCache.GetOrAdd(invokedMethod, FindCompatibleOverloads);

				foreach (var candidate in candidates)
				{
					// Accessibility depends on the calling type, not just the invoked method.
					if (testClassSymbol is not null && !context.Compilation.IsSymbolAccessibleWithin(candidate, testClassSymbol))
						continue;

					Report(context, invocationOperation.Syntax.GetLocation(), candidate.Parameters.Last());
					return;
				}
			}
		}, OperationKind.Invocation);

		ImmutableArray<IMethodSymbol> FindCompatibleOverloads(IMethodSymbol invokedMethod)
		{
			var parameters = invokedMethod.Parameters;
			var candidates = ImmutableArray.CreateBuilder<IMethodSymbol>();

			foreach (var member in invokedMethod.ContainingType.GetMembers(invokedMethod.Name))
				if (member is IMethodSymbol method)
				{
					var candidateParameters = method.Parameters;

					// Reject incompatible signatures before checking attributes or accessibility.
					if (candidateParameters.Length != parameters.Length + 1)
						continue;
					if (!SymbolEqualityComparer.Default.Equals(candidateParameters.Last().Type, cancellationTokenType))
						continue;

					var match = true;
					for (var idx = 0; idx < parameters.Length; ++idx)
						if (!SymbolEqualityComparer.Default.Equals(parameters[idx].Type, candidateParameters[idx].Type))
						{
							match = false;
							break;
						}

					if (!match)
						continue;

					if (attributeUsageAttribute is not null && obsoleteAttribute is not null)
					{
						// Non-overrides do not need the inherited attribute collection.
						var attributes = method.IsOverride ? method.GetAttributesWithInheritance(attributeUsageAttribute) : method.GetAttributes();
						if (attributes.Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, obsoleteAttribute)))
							continue;
					}

					candidates.Add(method);
				}

			return candidates.ToImmutable();
		}

		static void Report(
			OperationAnalysisContext context,
			Location location,
			IParameterSymbol parameter)
		{
			var builder = ImmutableDictionary.CreateBuilder<string, string?>();
			builder[Constants.Properties.ParameterName] = parameter.Name;
			builder[Constants.Properties.ParameterIndex] = parameter.Ordinal.ToString(CultureInfo.InvariantCulture);

			context.ReportDiagnostic(
					Diagnostic.Create(
						Descriptors.X1051_UseCancellationToken,
						location,
						builder.ToImmutable()
					)
				);
		}
	}

	protected override bool ShouldAnalyze(XunitContext xunitContext) =>
		Guard.ArgumentNotNull(xunitContext).HasV3References;
}
