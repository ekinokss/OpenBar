namespace AgentPulse.Core.Tests;

internal static class SampleData
{
    public const string InfoJson = """
        { "version": "2.2.7", "pid": 1234, "urls": ["http://127.0.0.1:9"] }
        """;

    public const string SessionsJson = """
        {
          "data": [
            {
              "id": "ses_root",
              "projectID": "project-agentpulse",
              "title": "Root task",
              "time": { "created": 1794470000000, "updated": 1794476400000, "busy": 1794476300000, "idle": 1794476400000, "viewed": 1794476300000 },
              "location": { "directory": "C:\\synthetic\\AgentPulse" },
              "outcome": "succeeded"
            },
            {
              "id": "ses_child",
              "parentID": "ses_root",
              "title": "Child task\nwith newline",
              "time": { "updated": 1794476500000 },
              "location": { "directory": "C:\\synthetic\\AgentPulse" }
            },
            {
              "id": "ses_failed",
              "title": "Failed task",
              "time": { "updated": 1794476600000 },
              "location": { "directory": "C:\\Other" },
              "outcome": "failed"
            },
            {
              "id": "ses_archived",
              "title": "Archived task",
              "time": { "updated": 1794476600000, "archived": 1794476700000 }
            }
          ]
        }
        """;

    public const string ActiveJson = """
        { "data": { "ses_root": { "type": "running" }, "ses_child": { "type": "running" } } }
        """;

    public const string PermissionsJson = """
        {
          "location": { "directory": "C:\\synthetic\\AgentPulse" },
          "data": [
            { "id": "perm_1", "sessionID": "ses_child", "action": "edit", "resources": [] }
          ]
        }
        """;

    public const string EmptyPermissionsJson = """
        { "location": { "directory": "C:\\synthetic\\AgentPulse" }, "data": [] }
        """;

    public const string EmptyFormJson = """
        { "data": [] }
        """;

    public const string QuestionFormJson = """
        {
          "data": [
            {
              "id": "frm_1",
              "sessionID": "ses_child",
              "title": "Questions",
              "metadata": { "kind": "question" },
              "fields": []
            }
          ]
        }
        """;

    public const string PermissionPendingJson = """
        {
          "data": [
            { "id": "perm_1", "sessionID": "ses_child", "action": "edit", "resources": [] }
          ]
        }
        """;

    public const string OtherFormJson = """
        {
          "data": [
            {
              "id": "frm_2",
              "sessionID": "ses_child",
              "title": "Form",
              "metadata": { "kind": "form" },
              "fields": []
            }
          ]
        }
        """;

    public const string CompletedSessionsJson = """
        {
          "data": [
            {
              "id": "ses_done",
              "title": "Finished task",
              "time": { "updated": 1794476700000, "idle": 1794476700000, "viewed": 1794476700000 },
              "location": { "directory": "C:\\synthetic\\AgentPulse" },
              "outcome": "succeeded"
            }
          ]
        }
        """;

    public const string UnreadSessionsJson = """
        {
          "data": [
            {
              "id": "ses_unread",
              "title": "Unread success",
              "time": {
                "created": 1794470000000,
                "updated": 1794476400000,
                "busy": 1794476300000,
                "idle": 1794476400000
              },
              "location": { "directory": "C:\\synthetic\\AgentPulse" },
              "outcome": "succeeded"
            }
          ]
        }
        """;

    public const string PageOneJson = """
        {
          "data": [
            { "id": "ses_page1", "title": "Page one", "time": { "updated": 1794476700000 }, "outcome": "succeeded" }
          ],
          "cursor": { "next": "cursor+/=" }
        }
        """;

    public const string PageTwoJson = """
        {
          "data": [
            { "id": "ses_page2", "title": "Page two", "time": { "updated": 1794476600000 }, "outcome": "succeeded" }
          ],
          "cursor": { "next": "" }
        }
        """;

    public const string PageWithCursorJson = """
        {
          "data": [
            { "id": "ses_more", "title": "More", "time": { "updated": 1794476700000 }, "outcome": "succeeded" }
          ],
          "cursor": { "next": "still-more" }
        }
        """;

    public const string OutsideActiveJson = """
        { "data": { "ses_outside": { "type": "running" } } }
        """;

    public const string OutsideSessionDetailJson = """
        {
          "data": {
            "id": "ses_outside",
            "title": "Outside window",
            "time": { "updated": 1794476700000 },
            "location": { "directory": "C:\\synthetic\\outside" }
          }
        }
        """;
}
