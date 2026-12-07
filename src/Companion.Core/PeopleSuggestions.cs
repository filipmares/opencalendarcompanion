using System.Text.Json.Nodes;

namespace Companion;

public static class PeopleSuggestions
{
    public static JsonObject CreateRequest(string query, int size, bool organizationUsersOnly = false) => new()
    {
        ["Cvid"] = Guid.NewGuid().ToString(),
        ["EntityRequests"] = new JsonArray(new JsonObject
        {
            ["EntityType"] = "People",
            ["Query"] = new JsonObject { ["QueryString"] = query },
            ["Size"] = size,
            ["Provenances"] = new JsonArray("Mailbox", "Directory"),
            ["Fields"] = organizationUsersOnly
                ? new JsonArray("Id", "ExternalDirectoryObjectId", "UserPrincipalName", "PeopleType", "PeopleSubtype")
                : new JsonArray(
                    "Id", "DisplayName", "EmailAddresses", "PeopleType", "PeopleSubtype", "PersonaId",
                    "PDLItemId", "ADObjectId", "CompanyName", "Department", "OfficeLocation", "JobTitle",
                    "ImAddress", "FeatureData", "GivenName", "Surname", "AdditionalNames", "Alias", "Phones",
                    "PersonId", "MRI", "ExternalDirectoryObjectId", "UserPrincipalName"),
            ["Filter"] = new JsonObject
            {
                ["And"] = organizationUsersOnly
                    ? new JsonArray(
                        new JsonObject { ["Term"] = new JsonObject { ["PeopleType"] = "Person" } },
                        new JsonObject { ["Term"] = new JsonObject { ["PeopleSubtype"] = "OrganizationUser" } })
                    : new JsonArray(
                        new JsonObject
                        {
                            ["Or"] = new JsonArray(
                                new JsonObject { ["Term"] = new JsonObject { ["PeopleType"] = "Person" } },
                                new JsonObject { ["Term"] = new JsonObject { ["PeopleType"] = "Group" } }),
                        },
                        new JsonObject
                        {
                            ["Or"] = new JsonArray(
                                new JsonObject { ["Term"] = new JsonObject { ["PeopleSubtype"] = "OrganizationUser" } },
                                new JsonObject { ["Term"] = new JsonObject { ["PeopleSubtype"] = "OrganizationContact" } },
                                new JsonObject { ["Term"] = new JsonObject { ["PeopleSubtype"] = "PersonalContact" } },
                                new JsonObject { ["Term"] = new JsonObject { ["PeopleSubtype"] = "PersonalDistributionList" } }),
                        }),
            },
        }),
        ["Scenario"] = new JsonObject { ["Name"] = "owa.react.people" },
        ["TextDecorations"] = "1",
        ["TimeZone"] = "UTC",
        ["LogicalId"] = Guid.NewGuid().ToString(),
    };
}
