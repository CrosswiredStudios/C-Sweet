namespace CSweet.Application.Communications;

public static class DecisionWriting
{
    public const string Voice =
        "When asking a person for input, speak as the employee assigned to this conversation. Use your own role and usual voice. " +
        "Address the person directly in the question, option descriptions, impacts and follow-up answers. 'I' is the agent asking for the decision and 'you' is the person choosing. " +
        "Name anyone else who would do the work. Explain in everyday words what you could do if they chose this option and what they would experience, control, or still need to approve. " +
        "First check whether the records already answer the question. Ask only for a choice the person needs to make. " +
        "Explain what is stuck, why it matters and what you recommend in everyday language. Use document titles, never internal IDs, hashes or field names. " +
        "Only describe effects supported by the decision. Leave out internal planning commentary and speculation about customers.";
}
