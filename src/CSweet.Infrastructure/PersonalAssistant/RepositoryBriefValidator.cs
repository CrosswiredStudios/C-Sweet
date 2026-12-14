using CSweet.Contracts.PersonalAssistant;

namespace CSweet.Infrastructure.PersonalAssistant;

public static class RepositoryBriefValidator
{
    public static void ValidateReview(RepositoryBusinessReview review)
    {
        if (review is null || string.IsNullOrWhiteSpace(review.BusinessName) ||
            review.Industry is null || review.Mission is null ||
            review.NextGoal is null || review.Summary is null ||
            review.Projects is null || review.Projects.Count > 50 || review.OpenQuestions is null ||
            review.OpenQuestions.Count > 20 || review.OpenQuestions.Any(x => x is null))
            throw new ArgumentException("Check the business name, company brief, project list and open questions.");
        foreach (var project in review.Projects)
            if (project is null || project.SourceId is null || project.Name is null ||
                project.Summary is null || project.Technology is null ||
                project.CurrentState is null || project.Evidence is null || project.Evidence.Count > 80)
                throw new ArgumentException("Check the project summaries and evidence lists.");
    }

    public static void ValidateEvidence(IReadOnlyList<RepositoryProjectBrief> projects, IReadOnlyList<RepositoryAnalysisInput> inputs)
    {
        if (projects is null || projects.Any(x => x is null || x.Evidence is null) || projects.Count != inputs.Count || projects.Select(x => x.SourceId).Distinct().Count() != inputs.Count ||
            projects.Any(project => !inputs.Any(input => input.SourceId == project.SourceId) ||
                project.Evidence.Any(e => e is null || e.SourceId != project.SourceId || !inputs.Any(input =>
                    input.SourceId == e.SourceId && input.Snapshot == e.Snapshot && input.Files.Any(file => file.Path == e.Path)))))
            throw new ArgumentException("The brief's evidence no longer matches the selected repository snapshots.");
    }
}
