using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Xunit.Analyzers;

static class CodeAnalysisExtensions
{
	extension(ICoreContext coreContext)
	{
		/// <summary>
		/// Gets a list of attribute types that includes:
		/// <list type="bullet">
		/// <item><c>DataAttribute</c></item>
		/// <item><c>ClassDataAttribute</c></item>
		/// <item><c>InlineDataAttribute</c></item>
		/// <item><c>MemberDataAttribute</c></item>
		/// </list>
		/// </summary>
		public ImmutableHashSet<INamedTypeSymbol> DataAttributeTypes =>
			new[] {
				coreContext.DataAttributeType,
				coreContext.ClassDataAttributeType,
				coreContext.InlineDataAttributeType,
				coreContext.MemberDataAttributeType,
			}.WhereNotNull().ToImmutableHashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

		/// <summary>
		/// Gets a list of attribute types that includes:
		/// <list type="bullet">
		/// <item><c>FactAttribute</c></item>
		/// <item><c>CulturedFactAttribute</c></item>
		/// <item><c>TheoryAttribute</c></item>
		/// <item><c>CulturedTheoryAttribute</c></item>
		/// </list>
		/// </summary>
		/// <remarks>Cultured attributes are only available in v3</remarks>
		public ImmutableHashSet<INamedTypeSymbol> FactAndTheoryAttributeTypes =>
			new[] {
				coreContext.FactAttributeType,
				coreContext.CulturedFactAttributeType,
				coreContext.TheoryAttributeType,
				coreContext.CulturedTheoryAttributeType,
			}.WhereNotNull().ToImmutableHashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

		/// <summary>
		/// Gets a list of attribute types that includes:
		/// <list type="bullet">
		/// <item><c>FactAttribute</c></item>
		/// <item><c>CulturedFactAttribute</c></item>
		/// </list>
		/// </summary>
		/// <remarks>Cultured attributes are only available in v3</remarks>
		public ImmutableHashSet<INamedTypeSymbol> FactAttributeTypes =>
			new[] {
				coreContext.FactAttributeType,
				coreContext.CulturedFactAttributeType,
			}.WhereNotNull().ToImmutableHashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

		/// <summary>
		/// Gets a list of attribute types that includes:
		/// <list type="bullet">
		/// <item><c>TheoryAttribute</c></item>
		/// <item><c>CulturedTheoryAttribute</c></item>
		/// </list>
		/// </summary>
		/// <remarks>Cultured attributes are only available in v3</remarks>
		public ImmutableHashSet<INamedTypeSymbol> TheoryAttributeTypes =>
			new[] {
				coreContext.TheoryAttributeType,
				coreContext.CulturedTheoryAttributeType
			}.WhereNotNull().ToImmutableHashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
	}

	extension(ICoreContextV3? coreContext)
	{
		/// <summary>
		/// Gets a list of attribute types that includes:
		/// <list type="bullet">
		/// <item><c>CulturedFactAttribute</c></item>
		/// <item><c>CulturedTheoryAttribute</c></item>
		/// </list>
		/// </summary>
		public ImmutableHashSet<INamedTypeSymbol> CulturedTestAttributeTypes =>
			coreContext is null
				? ImmutableHashSet<INamedTypeSymbol>.Empty
				: new[] {
					coreContext.CulturedFactAttributeType,
					coreContext.CulturedTheoryAttributeType
				}.WhereNotNull().ToImmutableHashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

		/// <summary>
		/// Gets a list of attribute types that includes:
		/// <list type="bullet">
		/// <item><c>DataAttribute</c></item>
		/// <item><c>ClassDataAttribute</c></item>
		/// <item><c>ClassDataAttribute&lt;T&gt;</c></item>
		/// <item><c>InlineDataAttribute</c></item>
		/// <item><c>MemberDataAttribute</c></item>
		/// </list>
		/// </summary>
		public ImmutableHashSet<INamedTypeSymbol> DataAttributeTypes_V3 =>
			new[] {
				coreContext?.DataAttributeType,
				coreContext?.ClassDataAttributeType,
				coreContext?.ClassDataAttributeOfTType,
				coreContext?.InlineDataAttributeType,
				coreContext?.MemberDataAttributeType,
			}.WhereNotNull().ToImmutableHashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
	}

	public static INamedTypeSymbol? FindNamedType(
		this IAssemblySymbol assembly,
		Func<INamedTypeSymbol, bool> selector)
	{
		Guard.ArgumentNotNull(assembly);
		Guard.ArgumentNotNull(selector);

		var visitor = new NamedTypeVisitor(selector);
		visitor.Visit(assembly);
		return visitor.MatchingType;
	}

	public static ImmutableArray<AttributeData> GetAttributesWithInheritance(
		this IMethodSymbol method,
		ITypeSymbol? attributeUsageType)
	{
		var result = new Dictionary<INamedTypeSymbol, List<AttributeData>>(SymbolEqualityComparer.Default);
		foreach (var attribute in method.GetAttributes())
			if (attribute.AttributeClass is not null)
				result.Add(attribute.AttributeClass, attribute);

		if (method.IsOverride && attributeUsageType is not null)
			for (var baseMethod = method.OverriddenMethod; baseMethod != null; baseMethod = baseMethod.OverriddenMethod)
				foreach (var attribute in baseMethod.GetAttributes())
				{
					if (attribute.AttributeClass is null || result.ContainsKey(attribute.AttributeClass))
						continue;

					var inherited = true;
					var allowMultiple = false;

					var usageAttribute = attribute.AttributeClass.GetAttributes().FirstOrDefault(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, attributeUsageType));
					if (usageAttribute is not null)
					{
						var inheritedNamedArgument =
							usageAttribute
								.NamedArguments
								.FirstOrDefault(n => n.Key == nameof(AttributeUsageAttribute.Inherited));

						if (inheritedNamedArgument.Value.Value is not null)
							inherited = (bool)inheritedNamedArgument.Value.Value;

						var allowMultipleNamedArgument =
							usageAttribute
								.NamedArguments
								.FirstOrDefault(n => n.Key == nameof(AttributeUsageAttribute.AllowMultiple));

						if (allowMultipleNamedArgument.Value.Value is not null)
							allowMultiple = (bool)allowMultipleNamedArgument.Value.Value;
					}

					if ((allowMultiple || !result.ContainsKey(attribute.AttributeClass)) && inherited)
						result.Add(attribute.AttributeClass, attribute);
				}

		return result.Values.SelectMany(x => x).ToImmutableArray();
	}

	public static (bool isInTestMethod, IOperation? lambdaOwner) IsInTestMethod(
		this IOperation operation,
		XunitContext xunitContext,
		CancellationToken cancellationToken)
	{
		Guard.ArgumentNotNull(operation);
		Guard.ArgumentNotNull(xunitContext);

		return operation.IsInTestMethod(xunitContext.Core.FactAndTheoryAttributeTypes, cancellationToken);
	}

	public static (bool isInTestMethod, IOperation? lambdaOwner) IsInTestMethod(
		this IOperation operation,
		ImmutableHashSet<INamedTypeSymbol> factAndTheoryAttributeTypes,
		CancellationToken cancellationToken,
		ConcurrentDictionary<(SyntaxTree Tree, TextSpan Span), bool>? testMethodCache = null)
	{
		Guard.ArgumentNotNull(operation);
		Guard.ArgumentNotNull(factAndTheoryAttributeTypes);

		if (factAndTheoryAttributeTypes.Count == 0)
			return (false, null);

		var semanticModel = operation.SemanticModel;
		if (semanticModel is null)
			return (false, null);

		IOperation? lambdaOwner = null;

		for (var parent = operation.Parent; parent is not null; parent = parent.Parent)
		{
			if (parent is IAnonymousFunctionOperation)
			{
				if (lambdaOwner is null)
				{
					lambdaOwner = parent;

					if (parent.Parent is IDelegateCreationOperation)
						for (var target = parent.Parent.Parent; target is not null; target = target.Parent)
							if (target is IArgumentOperation && target.Parent is IInvocationOperation invocationOperation)
							{
								lambdaOwner = invocationOperation;
								break;
							}
				}

				continue;
			}
			if (parent is ILocalFunctionOperation)
			{
				lambdaOwner = parent;
				continue;
			}
			if (parent is not IMethodBodyOperation methodBodyOperation)
				continue;
			if (methodBodyOperation.Syntax is not MethodDeclarationSyntax methodSyntax)
				continue;

			// Cache by declaration rather than symbol to preserve the existing treatment of partial methods.
			var cacheKey = (methodSyntax.SyntaxTree, methodSyntax.Span);
			if (testMethodCache is null || !testMethodCache.TryGetValue(cacheKey, out var insideTestMethod))
			{
				insideTestMethod = methodSyntax.AttributeLists.SelectMany(list => list.Attributes).Any(attr =>
				{
					var typeInfo = semanticModel.GetTypeInfo(attr, cancellationToken);
					return typeInfo.Type is INamedTypeSymbol attributeType && factAndTheoryAttributeTypes.Contains(attributeType);
				});

				testMethodCache?.TryAdd(cacheKey, insideTestMethod);
			}

			if (!insideTestMethod)
				return (false, null);

			return (true, lambdaOwner);
		}

		return (false, null);
	}

	public static bool IsPointer(
		this ExpressionSyntax expression,
		SemanticModel? semanticModel,
		CancellationToken cancellationToken) =>
			semanticModel?.GetTypeInfo(expression, cancellationToken).Type?.TypeKind == TypeKind.Pointer;

	public static bool IsTestClass(
		this ITypeSymbol? type,
		XunitContext xunitContext,
		bool strict)
	{
		Guard.ArgumentNotNull(xunitContext);

		if (type is null)
			return false;

		if (strict)
			return IsTestClassStrict(type, xunitContext);
		else
			return IsTestClassNonStrict(type, xunitContext);
	}

	static bool IsTestClassNonStrict(
		ITypeSymbol type,
		XunitContext xunitContext)
	{
		var factAttributeTypes = xunitContext.Core.FactAndTheoryAttributeTypes;
		if (factAttributeTypes.Count == 0)
			return false;

		return
			type
				.GetInheritedAndOwnMembers()
				.OfType<IMethodSymbol>()
				.Any(method =>
					method
						.GetAttributes()
						.Select(a => a.AttributeClass)
						.WhereNotNull()
						.Any(t => factAttributeTypes.Any(f => f.IsAssignableFrom(t)))
				);
	}

	static bool IsTestClassStrict(
		ITypeSymbol type,
		XunitContext xunitContext)
	{
		var factAttributeTypes = xunitContext.Core.FactAndTheoryAttributeTypes;
		if (factAttributeTypes.Count == 0)
			return false;

		return
			type
				.GetMembers()
				.OfType<IMethodSymbol>()
				.Any(method =>
					method
						.GetAttributes()
						.Select(a => a.AttributeClass)
						.WhereNotNull()
						.Any(t => factAttributeTypes.Contains(t))
				);
	}

	public static bool IsTestMethod(
		this IMethodSymbol? method,
		XunitContext xunitContext,
		ITypeSymbol attributeUsageType,
		bool strict)
	{
		Guard.ArgumentNotNull(xunitContext);

		if (method is null)
			return false;

		var factAttributeType = xunitContext.Core.FactAttributeType;
		var theoryAttributeType = xunitContext.Core.TheoryAttributeType;
		if (factAttributeType is null || theoryAttributeType is null)
			return false;

		var attributes = method.GetAttributesWithInheritance(attributeUsageType);
		var comparer = SymbolEqualityComparer.Default;

		return
			strict
				? attributes.Any(a => comparer.Equals(a.AttributeClass, factAttributeType) || comparer.Equals(a.AttributeClass, theoryAttributeType))
				: attributes.Any(a => factAttributeType.IsAssignableFrom(a.AttributeClass));
	}

	public static IOperation WalkDownImplicitConversions(this IOperation operation)
	{
		Guard.ArgumentNotNull(operation);

		var current = operation;
		while (current is IConversionOperation conversion && conversion.Conversion.IsImplicit)
			current = conversion.Operand;

		return current;
	}

	sealed class NamedTypeVisitor(Func<INamedTypeSymbol, bool> selector) :
		SymbolVisitor
	{
		readonly Func<INamedTypeSymbol, bool> selector = Guard.ArgumentNotNull(selector);

		public INamedTypeSymbol? MatchingType { get; private set; }

		public override void VisitAssembly(IAssemblySymbol symbol) =>
			Guard.ArgumentNotNull(symbol).GlobalNamespace.Accept(this);

		public override void VisitNamespace(INamespaceSymbol symbol)
		{
			Guard.ArgumentNotNull(symbol);

			if (MatchingType is not null)
				return;

			foreach (var member in symbol.GetMembers())
				member.Accept(this);
		}

		public override void VisitNamedType(INamedTypeSymbol symbol)
		{
			Guard.ArgumentNotNull(symbol);

			if (MatchingType is not null)
				return;

			if (selector(symbol))
			{
				MatchingType = symbol;
				return;
			}

			foreach (var nestedType in symbol.GetTypeMembers())
				nestedType.Accept(this);
		}
	}
}
