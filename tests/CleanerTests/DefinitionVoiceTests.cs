using InterviewCopilot;

namespace CleanerTests;

/// <summary>
/// "What is Java?" must sound like the candidate, and must never claim a tool
/// they do not have.
///
/// Session 418 got "Java lets you write code that runs on any platform with a
/// JVM", which the owner read as a textbook. Starting from the candidate's own
/// work fixes the tone, but the model could not be trusted to check the resume:
/// it said "Rust's the language I use" for a candidate with no Rust. So the app
/// checks, and these cases pin that check.
/// </summary>
internal static class DefinitionVoiceTests
{
    internal static int Run()
    {
        int failed = 0;

        void Case(string label, bool ok, string detail = "")
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {label}");
            if (!ok) { failed++; if (detail.Length > 0) Console.WriteLine($"        {detail}"); }
        }

        const string facts = "Pavan Krishna, Gen AI Engineer at UHG. Skills: Python, Java, Spring Boot, " +
                             "Kafka, PostgreSQL, Docker, Kubernetes, REST APIs, RAG pipelines. Ready to go live.";

        // Term extraction
        Case("term: What is Java?", PromptBuilder.DefinitionTerm("What is Java?") == "Java", PromptBuilder.DefinitionTerm("What is Java?"));
        Case("term: What is a REST API?", PromptBuilder.DefinitionTerm("What is a REST API?") == "REST API", PromptBuilder.DefinitionTerm("What is a REST API?"));
        Case("term: speech with no punctuation", PromptBuilder.DefinitionTerm("what is kafka exactly") == "kafka", PromptBuilder.DefinitionTerm("what is kafka exactly"));
        Case("term: define", PromptBuilder.DefinitionTerm("Define the CAP theorem.") == "CAP theorem", PromptBuilder.DefinitionTerm("Define the CAP theorem."));
        // Owner's live test, 2026-11-29: "And what is the Java?" missed the definition
        // rule and came back as one resume line with nothing about what Java is.
        Case("term: leading 'And' still a definition", PromptBuilder.DefinitionTerm("And what is the Java?") == "Java", PromptBuilder.DefinitionTerm("And what is the Java?"));
        Case("term: 'and, tell me what Kafka is'", PromptBuilder.DefinitionTerm("and, tell me what Kafka is") == "Kafka", PromptBuilder.DefinitionTerm("and, tell me what Kafka is"));
        Case("term: 'And what is Kafka and how have you used it' is not", PromptBuilder.DefinitionTerm("And what is Kafka and how have you used it?") == "");
        // Speed test, 2026-11-29: the answer opened "Kafka used for is a way to...".
        Case("term: 'What is Kafka used for?' asks its purpose, not a definition", PromptBuilder.DefinitionTerm("What is Kafka used for?") == "");

        // Compound and comparison questions are not plain definitions
        Case("term: 'and how have you used it' is not a definition", PromptBuilder.DefinitionTerm("What is Kafka and how have you used it?") == "");
        Case("term: difference between is not a definition", PromptBuilder.DefinitionTerm("What is the difference between an abstract class and an interface?") == "");
        Case("term: pros and cons is not a definition", PromptBuilder.DefinitionTerm("What are the pros and cons of microservices?") == "");
        Case("term: a dot inside a name is kept", PromptBuilder.DefinitionTerm("What is Node.js?") == "Node.js", PromptBuilder.DefinitionTerm("What is Node.js?"));
        Case("term: time complexity still is", PromptBuilder.DefinitionTerm("What is the time complexity of quicksort?") == "time complexity of quicksort");

        // On the resume: may say where it sits in their work
        Case("Java is in the facts", PromptBuilder.FactsMention(facts, "Java"));
        Case("lowercase speech still matches", PromptBuilder.FactsMention(facts, "kafka"));
        Case("Spring Boot matches as a phrase", PromptBuilder.FactsMention(facts, "Spring Boot"));
        Case("REST API matches REST APIs", PromptBuilder.FactsMention(facts, "REST API"));
        Case("RAG matches", PromptBuilder.FactsMention(facts, "RAG"));

        // Not on the resume: must never claim use
        Case("Rust is not in the facts", !PromptBuilder.FactsMention(facts, "Rust"));
        Case("Terraform is not in the facts", !PromptBuilder.FactsMention(facts, "Terraform"));
        Case("JavaScript is not Java", !PromptBuilder.FactsMention(facts, "JavaScript"));
        Case("Go is not 'go' in ordinary prose", !PromptBuilder.FactsMention(facts, "Go"));
        Case("Spring alone is not Spring Batch", !PromptBuilder.FactsMention(facts, "Spring Batch"));
        Case("no resume never claims use", !PromptBuilder.FactsMention("No resume provided.", "Java"));
        Case("empty resume never claims use", !PromptBuilder.FactsMention("", "Java"));

        // The reminder picked from that
        string onResume = PromptBuilder.DefinitionReminder("Java", facts);
        string offResume = PromptBuilder.DefinitionReminder("Rust", facts);
        Case("on-resume reminder starts from their work", onResume.Contains("Java is in the verified facts") && onResume.Contains("sits in your work"));
        Case("off-resume reminder forbids claiming use", offResume.Contains("Rust is NOT in the verified facts") && offResume.Contains("never say you use it"));
        Case("opens with the full name, never Java's", onResume.Contains("\"Java is\"") && onResume.Contains("Never write \"Java's\""));
        Case("off-resume answer connects to what they do have", offResume.Contains("connecting it to what the verified facts show"));
        Case("no resume: no connection line to invent", !PromptBuilder.DefinitionReminder("Rust", "").Contains("connecting it to what the verified facts show"));
        Case("both ban a bare lets-you explanation", onResume.Contains("lets you sentence") && offResume.Contains("lets you sentence"));

        // Round 66, live model: 16 of 16 definitions opened without their article ("Load balancer is a component", "Deadlock is
        // a situation"). The question says which one the term takes.
        Case("the question's article is kept", PromptBuilder.DefinitionArticle("What is a load balancer?", "load balancer") == "A" &&
             PromptBuilder.DefinitionArticle("What is an API gateway?", "API gateway") == "An" &&
             PromptBuilder.DefinitionArticle("Explain the CAP theorem.", "CAP theorem") == "The" &&
             PromptBuilder.DefinitionArticle("What is Kafka?", "Kafka") == "");
        // Round 77, live model: 4 of 6 SOLID answers named no principle and got the order wrong.
        Case("a named set keeps its names", PromptBuilder.DefinitionReminder("SOLID principles", facts).Contains("Liskov Substitution, Interface Segregation, Dependency Inversion") &&
             PromptBuilder.DefinitionReminder("ACID properties", facts).Contains("Atomicity, Consistency, Isolation, Durability") &&
             PromptBuilder.DefinitionReminder("TCP/IP layers", facts).Contains("name every part by its usual name") &&
             !PromptBuilder.DefinitionReminder("polymorphism", facts).Contains("named set") && !PromptBuilder.DefinitionReminder("polymorphism", facts).Contains("usual name"));
        // The question as asked goes to the general technical format, not the definition one: the names must be there too.
        Case("the question as asked carries the names too", string.Join("\n", PromptBuilder.BuildMessages(facts, "Explain the SOLID principles.", true)).Contains("Liskov Substitution") &&
             string.Join("\n", PromptBuilder.BuildMessages(facts, "What are the four pillars of OOP?", true)).Contains("Encapsulation, Abstraction, Inheritance, Polymorphism") &&
             string.Join("\n", PromptBuilder.BuildMessages(facts, "Explain the OSI model.", true)).Contains("Data Link, Network, Transport") &&
             !string.Join("\n", PromptBuilder.BuildMessages(facts, "How does a hash map work?", true)).Contains("named set"));
        Case("the opening carries it", PromptBuilder.DefinitionReminder("load balancer", facts, "A").Contains("\"A load balancer is\", exactly so") &&
             PromptBuilder.DefinitionReminder("Java", facts).Contains("\"Java is\""));

        Console.WriteLine();
        Console.WriteLine(failed == 0 ? "definition voice: all passed" : $"definition voice: {failed} FAILED");
        return failed;
    }
}
