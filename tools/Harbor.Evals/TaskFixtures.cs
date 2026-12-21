using System.Text.Json;

namespace Harbor.Evals;

/// <summary>Validation for optional task-scoped isolated-HOME fixtures.</summary>
internal static class TaskFixtures
{
    public static bool TryValidatePermissionRules(string json, out string error)
    {
        error = string.Empty;
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "permissionRulesFile must contain a JSON object keyed by agent name.";
                return false;
            }

            int agents = 0;
            int rules = 0;
            foreach (JsonProperty agent in root.EnumerateObject())
            {
                if (string.IsNullOrWhiteSpace(agent.Name) || agent.Value.ValueKind != JsonValueKind.Array)
                {
                    error = $"permissionRulesFile entry '{agent.Name}' must be an array of permission rules.";
                    return false;
                }

                agents++;
                int index = 0;
                foreach (JsonElement rule in agent.Value.EnumerateArray())
                {
                    if (rule.ValueKind != JsonValueKind.Object
                        || !TryGetProperty(rule, "Permission", out JsonElement permission)
                        || permission.ValueKind != JsonValueKind.String
                        || string.IsNullOrWhiteSpace(permission.GetString()))
                    {
                        error = $"permissionRulesFile entry '{agent.Name}' rule {index} must have a string Permission.";
                        return false;
                    }

                    if (!TryGetProperty(rule, "Pattern", out JsonElement pattern)
                        || pattern.ValueKind != JsonValueKind.String
                        || string.IsNullOrWhiteSpace(pattern.GetString()))
                    {
                        error = $"permissionRulesFile entry '{agent.Name}' rule {index} must have a string Pattern.";
                        return false;
                    }

                    if (!TryGetProperty(rule, "Action", out JsonElement action)
                        || action.ValueKind != JsonValueKind.Number
                        || !action.TryGetInt32(out int actionValue)
                        || actionValue is < 0 or > 2)
                    {
                        error = $"permissionRulesFile entry '{agent.Name}' rule {index} must have numeric Action 0, 1 or 2.";
                        return false;
                    }

                    rules++;
                    index++;
                }
            }

            if (agents == 0 || rules == 0)
            {
                error = "permissionRulesFile must define at least one agent permission rule.";
                return false;
            }

            return true;
        }
        catch (JsonException ex)
        {
            error = "permissionRulesFile is not valid JSON: " + ex.Message;
            return false;
        }
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}
