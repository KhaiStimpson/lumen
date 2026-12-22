using Lumen.Code.TypeScript.Modules;

namespace Lumen.Code.TypeScript.Navigation;

internal static partial class TsCodeReader
{
    /// <summary>Scopes looked through for one name. Real code nests in the tens.</summary>
    private const int MaxScopes = 200;

    private sealed partial class Reading
    {
        /// <summary>Second pass: every name that isn't a declaration.</summary>
        public void Use()
        {
            for (int i = 1; i < tree.Nodes.Count; i++)
            {
                if (_taken[i])
                {
                    continue;
                }

                TypeScriptNode node = tree.Nodes[i];
                TypeScriptNode parent = tree.Nodes[node.Parent];
                switch (node.Kind)
                {
                    case "identifier" when IsTag(i) && char.IsAsciiLetterLower(tree.Text[node.Start]):
                        // <div>: the browser's, not a name of the code.
                        break;
                    case "identifier" when node.Field == "property" && parent.Kind is "nested_identifier" or "member_expression":
                        Member(i, isType: false);
                        break;
                    case "identifier" or "shorthand_property_identifier":
                        Add(i, isType: false);
                        break;
                    case "type_identifier" when parent.Kind == "nested_type_identifier":
                        Member(i, isType: true);
                        break;
                    case "type_identifier":
                        Add(i, isType: true);
                        break;
                    case "property_identifier" or "private_property_identifier" when parent.Kind is "member_expression" or "nested_identifier":
                        Member(i, isType: false);
                        break;
                    case "property_identifier" when parent.Kind == "jsx_attribute" && Component(node.Parent) is { } component:
                        _names.Add(new TsName(node.Start, Length(i)) { Owner = component, IsProp = true });
                        break;
                }
            }

            file.SetNames(_names);
        }

        private void Add(int i, bool isType)
        {
            string name = Text(i);
            TsSymbol? symbol = null;
            Scope? scope = ScopeOf(i);

            // export { Order } passes on whichever there is, a type or a value.
            bool isEither = tree.Nodes[tree.Nodes[i].Parent].Kind is "export_specifier" or "export_statement";
            for (int hops = 0; scope is not null && symbol is null && hops < MaxScopes; hops++, scope = scope.Parent)
            {
                symbol = (isType ? scope.Types : scope.Values)?.GetValueOrDefault(name) ?? (isEither ? scope.Types?.GetValueOrDefault(name) : null);
            }

            _names.Add(new TsName(tree.Nodes[i].Start, Length(i)) { Symbol = symbol, IsType = isType, Use = UseOf(i) });
        }

        private void Member(int i, bool isType)
        {
            int access = tree.Nodes[i].Parent;
            int? from = tree.Child(access, "object") ?? tree.Child(access, "module");
            TsShape? owner = from is not { } node ? null
                : tree.Nodes[node].Kind == "nested_identifier" && tree.Child(node, "property") is null ? null
                : ValueShape(node);
            _names.Add(new TsName(tree.Nodes[i].Start, Length(i)) { Owner = owner ?? new TsShape([]), IsType = isType, Use = UseOf(access) });
        }

        /// <summary>The component an attribute is given to; null for the browser's elements.</summary>
        private TsShape? Component(int attribute)
        {
            int element = tree.Nodes[attribute].Parent;
            return tree.Child(element, "name") is { } name && !(tree.Nodes[name].Kind == "identifier" && char.IsAsciiLetterLower(tree.Text[tree.Nodes[name].Start])) ? ValueShape(name) : null;
        }

        private bool IsTag(int node) => tree.Nodes[tree.Nodes[node].Parent].Kind is "jsx_opening_element" or "jsx_self_closing_element" or "jsx_closing_element";

        private TsNameUse UseOf(int node)
        {
            int parent = tree.Nodes[node].Parent;
            while (tree.Nodes[parent].Kind is "generic_type" or "parenthesized_expression" or "non_null_expression"
                || (tree.Nodes[parent].Kind == "satisfies_expression" && tree.Nodes[parent].Start == tree.Nodes[node].Start))
            {
                (node, parent) = (parent, tree.Nodes[parent].Parent);
            }

            switch (tree.Nodes[parent].Kind)
            {
                case "jsx_opening_element" or "jsx_self_closing_element":
                    return TsNameUse.Render;
                case "jsx_closing_element":
                    return TsNameUse.Closing;
                case "call_expression" when tree.Nodes[node].Field == "function":
                case "new_expression" when tree.Nodes[node].Field == "constructor":
                    return TsNameUse.Call;

                // The grammar reads await api.get<Order>('/x') as (await api.get)<Order>('/x').
                case "await_expression" when tree.Nodes[parent].Field == "function":
                    return TsNameUse.Call;
                case "extends_clause" when tree.Nodes[node].Field is "value" or null:
                case "extends_type_clause" or "class_heritage":
                    return TsNameUse.Extends;
                case "implements_clause":
                    return TsNameUse.Implements;
                default:
                    return TsNameUse.Reference;
            }
        }
    }
}
