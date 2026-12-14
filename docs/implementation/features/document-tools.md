# Optional document tools

## Try the storyboard

1. In **Settings → Plugins → Install → Upload bundle**, choose
   [Storyboard.csdt](../../../Plugins/DocumentTools/Storyboard.csdt). Review the publisher,
   views, document types and manifest digest. Select one business, approve and install.
2. Open **Documents** in that business. Choose the **Storyboard** starter for scenes
   or **Manuscript** for chapters. The same choices appear under **New document**.
   Enter just a title to add cards in the workspace, or paste the following Markdown.

   ```markdown
   # The last ferry

   ## The empty pier
   Mara finds a handwritten passenger list underneath the ticket window.

   ## An extra passenger
   The last name on the list belongs to her missing brother.
   ```

3. Choose **Create document**. The selected view opens automatically. For an existing
   document of either type, open the **Storyboard** tab. Add a card, or edit its title
   or text and choose **Apply to draft**. Use the arrow buttons to reorder cards.
   Check the same draft in **Edit**. Choose **Save draft** to create a revision.
   Use **History** to compare it with an earlier revision. Submission for review is a
   separate action under **Edit**.
4. Optionally install [Manuscript.csdt](../../../Plugins/DocumentTools/Manuscript.csdt)
   in the same business. Reopen the manuscript to see **Outline** alongside **Storyboard**.
   Both views edit the same source. The outline also works on its own. When creating
   a manuscript, choose the first view under **Open in**.
5. Disable or remove either tool under **Settings → Plugins → Installed**. Reopen the
   document to refresh the available views. Markdown, history and approval records remain.

Save changes before navigating away. If another author saves first, copy your local
edits before discarding them and applying them to the new source. The editor never
submits the intervening revision on your behalf.

## Declare a view

The library and creation dialog use `DocumentStarter.ForViews` to group enabled
views by exact document type. Each new type gets one illustrated starter. Adding a
view for a built-in type preserves its template. The host derives artwork from the
declared layout and uses the item label and heading level for editing. Existing
packages require no new fields. `ArtifactWorkspace.InitialView` is a preference for
a newly created document and only opens a view returned by its authorized detail read.

`DocumentToolPackage` is a UTF-8 JSON file with a `.csdt` extension and a 32 KiB limit.
The schema is strict. The following example works for a training business without
adding a new page to Headquarters.

```json
{
  "format": "document-tools.v1",
  "id": "org.example.lesson-plan",
  "name": "Lesson planner",
  "version": "1.0.0",
  "publisher": { "id": "org.example", "name": "Example" },
  "views": [
    {
      "capability": "lesson.sequence.v1",
      "documentType": "lesson-plan",
      "title": "Lessons",
      "layout": "cards",
      "itemLabel": "Lesson",
      "headingLevel": 2
    }
  ]
}
```

Each package declares 1–12 views. A capability and document type pair must be unique.
Use lowercase identifiers and versioned capabilities. Titles and labels are plain text.
The native layouts are `cards` and `outline`. `headingLevel` selects H1–H6. A section runs
from a top-level, unindented Markdown heading starting with the specified number of
`#` characters through the next heading of that same level. The last section runs to
the end. Place any introductory material before the first section. Fenced examples
and quoted headings stay inside their section. Another heading of the selected level
in a section body starts a new section. Use subordinate headings for internal structure.

`PluginBundleImportService.PreviewAsync` sends these files to
`DocumentToolCatalog.PreviewAsync` before the executable bundle path. The catalog
validates the narrow declaration, computes the SHA-256 of the generated manifest and
stores an immutable preview. The publisher label is self-declared. The digest identifies
the reviewed content and does not certify a publisher. Tools use the existing service
installation records, organization scope, plugin administrator review and staged
update lifecycle. They have no build, runtime, schedule, web access or credential grants.
An update must retain the plugin and publisher IDs and increase the version.

## Require a view when hiring

An agent's `csweet-plugin.json` can include this top-level declaration.

```json
"documentTools": {
  "requires": ["storyboard.manage.v1"],
  "optional": ["manuscript.outline.v1"]
}
```

These keys describe tools for human collaborators. Agents use the existing
`platform.artifact.*` capabilities under their own grants. A view is never a broker
command, an execution permission or access to a file. Declare a required view only
when it is essential to the handoff. For other helpers use `optional`.

`AgentImportPreviewService` lists requirements during review.
`OrganizationUserService.CreateAsync` and `BusinessOnboardingService` check the hiring
business. A missing requirement returns `document_tool_required`. Install or enable a
compatible provider and repeat the hire. No plugin is installed automatically.
`AgentDefinitionInstallationSynchronizer` retains an existing installation while an
upgrade lacks a required tool. A later reconciliation can apply it after setup.
Optional tools never block hiring. Disabling a view does not terminate existing agents
or revoke ordinary document permissions.

## Shared editing and review

`ArtifactDocumentService.ListViewsAsync` backs the membership-checked
`GET /api/organizations/{organizationId}/documents/views` route. `GetAsync` returns only
matching views after the normal document read check. `DocumentToolCatalog.ListAsync`
filters by business, active revision, readiness, grants and manifest digest.
`ArtifactWorkspace` renders `DocumentSectionView` only outside pinned and review-only
surfaces. `DocumentSections` partitions the original Markdown using Markdig.
No separate document database, scripts or plugin-controlled HTML are involved.

`ArtifactWorkspace.SaveAsync` verifies the revision receipt, reloads the document and
submits only the verified revision on explicit request. `DocumentRevisionDiff` compares
saved text in History even without installed tools. A large rewrite is shown as one
replacement to bound comparison work. Individual tracked suggestions, inline comment
threads and executable third-party renderers are outside this format.

Regression coverage lives in `DocumentToolTests`, `DocumentApprovalRenderingTests`
and `PluginSettingsTests`. The `AgentHarness` scenario
`AgentStoryboardSurvivesRestartRedeliveryAndToolRemoval` dispatches a scripted author
through the SDK and the real artifact broker, saves a human edit, removes the tool,
then replays the event on a fresh host over retained platform state.
