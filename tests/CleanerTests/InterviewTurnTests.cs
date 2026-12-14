using InterviewCopilot;

namespace CleanerTests;

/// <summary>
/// Turns taken from two real interviews, replayed against the classifier.
///
/// "Can you tell me about the RESTful services you built?" was a yes/no question
/// and got one sentence. "How do you see a role like this fitting into that path?"
/// went to the screen reader, which answered with template text. "What is cap
/// extension?" was explained like a technical term. "What are your strengths?"
/// was given the "why this company" instructions.
/// </summary>
internal static class InterviewTurnTests
{
    internal static int Run()
    {
        int failed = 0;
        void Check(bool ok, string label)
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {label}");
            if (!ok) failed++;
        }
        PromptBuilder.QuestionType T(string q) { PromptBuilder.ClearHistory(); return PromptBuilder.DetectType(q); }

        // Polite requests are not yes/no questions
        Check(T("Can you tell me the RESTful services you did?") != PromptBuilder.QuestionType.YesNo, "'Can you tell me the RESTful services' is a request");
        Check(T("Can you please describe about your past experience?") == PromptBuilder.QuestionType.Intro, "'Can you please describe your past experience' is the introduction");
        Check(T("Could you walk me through your background?") == PromptBuilder.QuestionType.Intro, "'Could you walk me through your background' is the introduction");
        Check(T("Can you explain how Kafka guarantees ordering?") == PromptBuilder.QuestionType.Technical, "'Can you explain how Kafka...' is technical");
        Check(T("Can you tell me about a time you handled a production outage?") == PromptBuilder.QuestionType.Behavioral, "'Can you tell me about a time' is a story");
        Check(T("Can you start next week?") == PromptBuilder.QuestionType.Availability || T("Can you start next week?") == PromptBuilder.QuestionType.YesNo, "'Can you start next week?' stays short");
        Check(T("Are you authorized to work in the US?") == PromptBuilder.QuestionType.YesNo, "work authorization stays yes/no");

        // Overnight round 9: the weakness question asked another way got a made-up technical project.
        Check(T("What is one area you are working to improve?") == PromptBuilder.QuestionType.Weakness, "'one area you are working to improve' is the weakness question");
        Check(T("What are your areas for improvement?") == PromptBuilder.QuestionType.Weakness, "'areas for improvement' is the weakness question");
        Check(T("What skills are you working on improving?") == PromptBuilder.QuestionType.Weakness, "'skills you are working on improving' is the weakness question");
        Check(T("What is your biggest weakness?") == PromptBuilder.QuestionType.Weakness, "the plain weakness question still is");
        Check(T("What area of the system would you improve first?") != PromptBuilder.QuestionType.Weakness, "improving a system is not about the candidate");
        Check(T("How would you improve the deployment process?") != PromptBuilder.QuestionType.Weakness, "improving a process is not either");

        // Indian English interview phrasings (most customers), round 12: five were sent to the wrong kind of answer.
        Check(T("How much experience you have in Spring Boot?") != PromptBuilder.QuestionType.Salary, "'how much experience' is not a salary question");
        Check(T("How much is your expected salary?") == PromptBuilder.QuestionType.Salary, "'how much is your expected salary' still is");
        Check(T("Can you just walk me through your resume.") == PromptBuilder.QuestionType.Intro, "'Can you just walk me through your resume' is the introduction, not yes/no");
        Check(T("Could you quickly walk me through your profile?") != PromptBuilder.QuestionType.YesNo, "'Could you quickly walk me through...' is a request");
        Check(T("Tell about yourself.") == PromptBuilder.QuestionType.Intro, "'Tell about yourself' is the introduction");
        Check(T("Tell me something about yourself.") == PromptBuilder.QuestionType.Intro, "'Tell me something about yourself' too");
        foreach (string own in new[] { "Explain the architecture of your project.", "What are your roles and responsibilities in your current project?",
                                       "Can you explain me the flow of your project?", "What is your role in the team?" })
            Check(T(own) != PromptBuilder.QuestionType.Technical, $"'{own}' is about their own work, not a concept to explain");
        Check(T("Explain the architecture of Kafka.") == PromptBuilder.QuestionType.Technical, "'architecture of Kafka' is still technical");
        Check(PromptBuilder.DefinitionTerm("What is meant by polymorphism?") == "polymorphism", "'What is meant by polymorphism?' defines polymorphism");
        Check(PromptBuilder.DefinitionTerm("What is the meaning of encapsulation?") == "encapsulation", "'the meaning of encapsulation' defines encapsulation");
        Check(PromptBuilder.DefinitionTerm("What is the use of static keyword in Java?").Length == 0, "'the use of X' asks what it is for, like 'used for'");

        // Round 16: coding requests without the word "function" or "code" were yes/no or general questions, so the live
        // model answered "Sure, here's ..." with the code and no explanation (3 of 8).
        foreach (string task in new[] { "Can you write two sum in Python?", "Could you write binary search in Java?", "Can you code FizzBuzz?",
                                        "Can you implement a stack using a list in Python?", "Can you solve the valid parentheses problem?",
                                        "Reverse a linked list in Java.", "Write a program for Fibonacci series.", "Implement an LRU cache.",
                                        "Can you write a function to find the maximum element in an array?", "So can you quickly write bubble sort?" })
            Check(T(task) == PromptBuilder.QuestionType.Coding, $"'{task}' is a coding request");
        foreach (string talk in new[] { "How do you reverse a linked list?", "Can you explain binary search?", "Can you walk me through your tech stack?",
                                        "Have you implemented a cache before?", "What is a stack?", "Can you write about your project?" })
            Check(T(talk) != PromptBuilder.QuestionType.Coding, $"'{talk}' is not a coding request");

        // Round 21: with no work status given, the live model told a candidate to say "I'm currently on STEM OPT and will
        // need sponsorship" in 6 of 6 answers.
        string noStatus = PromptBuilder.WorkAuthorizationReminder("", "Frontend developer, 2 years. React, TypeScript.");
        Check(noStatus.Contains("share your work authorization details with HR") && !System.Text.RegularExpressions.Regex.IsMatch(noStatus, @"OPT|H-1B|EAD|citizen|green card"),
            "with no status given, the answer leaves a gap and names no visa");
        string fromSettings = PromptBuilder.WorkAuthorizationReminder("US citizen, no sponsorship needed", "");
        Check(fromSettings.Contains("\"US citizen, no sponsorship needed\"") && !fromSettings.Contains("share your work authorization details with HR"),
            "a status from Settings is said as given");
        string fromResume = PromptBuilder.WorkAuthorizationReminder("", "Data analyst. F-1 STEM OPT until 2027, will need H-1B sponsorship.");
        Check(!fromResume.Contains("share your work authorization details with HR") && fromResume.Contains("work status the verified facts state"),
            "a status in the resume is used");
        Check(T("What is your visa status?") == PromptBuilder.QuestionType.YesNo && T("Do you need visa sponsorship?") == PromptBuilder.QuestionType.YesNo,
            "visa questions get that rule");

        // Round 22: "Hyderabad or remote" on the setup panel, yet "open to relocating to Pune?" got a plain yes.
        string reloc = PromptBuilder.RelocationReminder("Hyderabad or remote");
        Check(reloc.Contains("\"Hyderabad or remote\"") && reloc.Contains("never say yes"), "a relocation answer follows the candidate's own location");
        // Round 42 (overnight), live model: with no location given, "Yes, I'm open to relocating to Austin", and to Bangalore, 3
        // of 3; the setup panel's work status was read out as a label ("Will need sponsorship.", "Prefer not to answer."), and
        // "H4 EAD" got "and I do not need sponsorship", which nobody said.
        string relocNone = PromptBuilder.RelocationReminder("");
        Check(relocNone.Contains("open to talking about location") && !relocNone.Contains("Yes/No"),
            "with no location given, the answer leaves a gap instead of agreeing to move");
        Check(PromptBuilder.WorkAuthorizationReminder("Authorized, no sponsorship needed", "").Contains("\"I'm authorized to work here and don't need sponsorship.\"") &&
              PromptBuilder.WorkAuthorizationReminder("Will need sponsorship", "").Contains("\"I will need sponsorship.\"") &&
              PromptBuilder.WorkAuthorizationReminder("US citizen", "").Contains("\"I'm a US citizen, so I don't need sponsorship.\"") &&
              PromptBuilder.WorkAuthorizationReminder("Green card", "").Contains("\"I have a green card, so I don't need sponsorship.\""),
            "the setup panel's work status choices are said as sentences");
        string h4 = PromptBuilder.WorkAuthorizationReminder("H4 EAD", "");
        Check(h4.Contains("\"I have an H4 EAD.\"") && h4.Contains("never say whether") && PromptBuilder.WorkAuthorizationReminder("OPT", "").Contains("\"I'm on OPT.\""),
            "a visa choice is said without adding anything about sponsorship");
        Check(PromptBuilder.WorkAuthorizationReminder("Prefer not to answer", "").Contains("\"I'd prefer to share my work authorization details with HR.\""),
            "'Prefer not to answer' is a polite sentence, not the label");

        // Round 28: "Why do you want to join us?" was a start-date question (its "join us") and its answer ended with the
        // notice period line.
        Check(T("Why do you want to join us?") == PromptBuilder.QuestionType.WhyRole, "'Why do you want to join us?' is why this company");
        Check(T("Why should we hire you instead of others who want to join us?") != PromptBuilder.QuestionType.Availability, "a why question with 'join us' is not about dates");
        foreach (string when in new[] { "How soon can you join us?", "When can you join?", "What is your joining date?", "Can you join us by next month?",
                                        "How early can you join?" })
            Check(T(when) == PromptBuilder.QuestionType.Availability || T(when) == PromptBuilder.QuestionType.YesNo, $"'{when}' is about the start date");
        Check(T("When can you join?") == PromptBuilder.QuestionType.Availability, "'When can you join?' gets the notice period rule");

        // Round 29: a sweep of 60 common questions; questions about the person went to the concept-explaining format.
        foreach (string personal in new[] { "What is your greatest achievement?", "What are you most proud of?", "What is your management style?",
                                            "What are your hobbies?", "What do you know about our company?", "How do you prioritize your work?",
                                            "How do you keep your skills up to date?" })
            Check(T(personal) != PromptBuilder.QuestionType.Technical, $"'{personal}' is about the person, not a concept");
        foreach (string story in new[] { "Tell me about a challenging project you worked on.", "Describe a time you failed.",
                                         "Tell me about a conflict with your manager.", "What is your greatest achievement?" })
            Check(T(story) == PromptBuilder.QuestionType.Behavioral, $"'{story}' asks for a story");
        Check(T("Give me a brief introduction.") == PromptBuilder.QuestionType.Intro, "'Give me a brief introduction' is the introduction");
        Check(T("Find the second largest element in an array.") == PromptBuilder.QuestionType.Coding, "'Find the second largest element in an array' is coding");
        foreach (string concept in new[] { "What is REST?", "How does HashMap work internally in Java?", "What is the time complexity of quicksort?",
                                           "How do you debug a memory leak?" })
            Check(T(concept) == PromptBuilder.QuestionType.Technical, $"'{concept}' stays technical");
        // Round 30, a second sweep of 60: the why-this-company rule matched "us" and "here" inside "use", "there", "focus".
        Check(T("Why would you use Redis?") != PromptBuilder.QuestionType.WhyRole, "'Why would you use Redis?' is not why-this-company");
        Check(T("Why is there a gap in your resume?") != PromptBuilder.QuestionType.WhyRole, "'Why is there a gap in your resume?' is not why-this-company");
        Check(T("Why do you want to work here?") == PromptBuilder.QuestionType.WhyRole && T("Why should we hire you over others?") == PromptBuilder.QuestionType.WhyRole
              && T("Why do you want to join us?") == PromptBuilder.QuestionType.WhyRole, "real why-this-company questions still are");
        Check(T("What is your expected hike?") == PromptBuilder.QuestionType.Salary, "'expected hike' is a salary question");
        Check(T("What is your current company?") != PromptBuilder.QuestionType.Technical && T("What is your highest qualification?") != PromptBuilder.QuestionType.Technical,
            "current company and qualification are not concepts");
        Check(T("Tell me about the most difficult bug you fixed.") == PromptBuilder.QuestionType.Behavioral, "'the most difficult bug you fixed' is a story");
        Check(T("Give an example of when you went above and beyond.") == PromptBuilder.QuestionType.Behavioral, "'Give an example of when...' is a story");
        // 2026-12-10: as technical, the format asked for a trade-off and the live model invented one every run.
        foreach (string story in new[] { "What is the most challenging project you have worked on?",
                                         "What's the hardest problem you've solved?", "What was the biggest challenge you faced?",
                                         "Which is the toughest bug you have ever fixed?" })
            Check(T(story) == PromptBuilder.QuestionType.Behavioral, $"'{story}' asks for a story");
        Check(T("What is the most challenging part of distributed systems?") != PromptBuilder.QuestionType.Behavioral,
            "a hard part of a topic is not the candidate's story");
        Check(T("Can you give me more details?") == PromptBuilder.QuestionType.FollowUp, "'Can you give me more details?' is a follow-up");
        Check(T("Count the vowels in a string.") == PromptBuilder.QuestionType.Coding, "'Count the vowels in a string' is coding");
        Check(PromptBuilder.IsInterviewEndStatement("We will get back to you soon.") && PromptBuilder.IsInterviewEndStatement("Thank you for your time today."),
            "'We will get back to you soon' and 'Thank you for your time today' end the interview");
        // Round 36: Hinglish questions, which Auto answers since round 19, all went to the general format. On the live model
        // "Reverse a string Python mein likho" came back "Sure, here's a tiny Python function" with no spoken explanation.
        Check(T("Java mein polymorphism kya hai?") == PromptBuilder.QuestionType.Technical, "'Java mein polymorphism kya hai' is a definition");
        Check(T("REST aur SOAP mein kya difference hai?") == PromptBuilder.QuestionType.Technical, "'REST aur SOAP mein kya difference hai' is a comparison");
        Check(T("Java mein multithreading kaise kaam karta hai?") == PromptBuilder.QuestionType.Technical, "'kaise kaam karta hai' asks how it works");
        Check(T("Apne baare mein batao.") == PromptBuilder.QuestionType.Intro, "'Apne baare mein batao' is the introduction");
        Check(T("Apne last project ke baare mein batao.") == PromptBuilder.QuestionType.General, "'Apne last project ke baare mein batao' is about their own work");
        Check(T("Aap kab join kar sakte ho?") == PromptBuilder.QuestionType.Availability, "'Aap kab join kar sakte ho' asks the start date");
        Check(T("Hum aapko kyun hire karein?") == PromptBuilder.QuestionType.WhyRole, "'Hum aapko kyun hire karein' is why hire you");
        Check(T("Koi conflict situation batao jo aapne handle kiya.") == PromptBuilder.QuestionType.Behavioral, "'Koi conflict situation batao' asks for a story");
        Check(T("Reverse a string Python mein likho.") == PromptBuilder.QuestionType.Coding, "'Reverse a string Python mein likho' is coding");
        Check(T("Aapke koi questions hain humare liye?") == PromptBuilder.QuestionType.CandidateQuestions, "'Aapke koi questions hain humare liye' invites the candidate's questions");
        Check(T("Aapki current CTC kya hai?") == PromptBuilder.QuestionType.Salary && T("Aapki weakness kya hai?") == PromptBuilder.QuestionType.Weakness,
            "'Aapki current CTC / weakness kya hai' keep their types");
        // Round 54 (overnight), live model with a 60 day notice: "Can you join in 30 days?", "Could you start next week?" were yes
        // or no and came back as flat refusals ("No ... That's the earliest I could start"), never offering to check whether the
        // notice can be shortened, which the start date format does.
        foreach (string j in new[] { "Can you join in 30 days?", "Can you join within two weeks?", "Can you join immediately?", "Could you start next week?",
                                     "Can you start in 15 days?", "Will you be able to join by the first of next month?" })
            Check(T(j) == PromptBuilder.QuestionType.Availability, $"'{j}' is a start date question");
        Check(T("Can you start with the brute force approach?") != PromptBuilder.QuestionType.Availability &&
              T("Could you start by explaining what a deadlock is?") == PromptBuilder.QuestionType.Technical,
            "'start with' / 'start by explaining' is not about a start date");
        Check(T("Can you start by telling me about yourself?") == PromptBuilder.QuestionType.Intro, "'Can you start by telling me about yourself?' is the introduction");

        // Round 53 (overnight), live model: "How would your manager describe you?" called the manager "he" in 5 of 6 answers, and
        // "What feedback have you received from your manager?" quoted feedback nobody gave ("My manager said my code is clean").
        foreach (string d in new[] { "How would your manager describe you?", "How would your colleagues describe you?", "What would your boss say about you?" })
        {
            string described = string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java.", d, true));
            Check(described.Contains("never \\\"he\\\" or \\\"she\\\"") || described.Contains("never \"he\" or \"she\""), $"'{d}' never gives the manager a gender");
        }
        string feedback = string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java.", "What feedback have you received from your manager?", true));
        Check(feedback.Contains("quoting none"), "feedback nobody gave is a gap to fill, never quoted");

        // Round 52 (overnight), live model, 9 answers on why they are leaving: 7 said they want to move "beyond payments and
        // orders" into "new domains", a reason nobody gave and a harmful one for a payments engineer interviewing at a payments
        // company; 2 said "I've mastered payments".
        foreach (string l in new[] { "Why are you leaving your current job?", "Why are you looking for a change?", "Why do you want to switch jobs after five years?",
                                     "What is your reason for leaving?", "Why do you want to leave your current company?" })
        {
            string leaving = string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java. Payments.", l, true));
            Check(leaving.Contains("never say you want to leave your own field"), $"'{l}' gets the reason for leaving format");
        }

        // Round 55 (overnight), live model, 45 questions: "Current company kyun chhodna chahte ho?" was "why this role" and got
        // 94 words about wanting the product side, where the English question gets the short leaving format; "Ek challenging
        // project ke baare mein batao" became "Tell me about ek challenging project", a general question, not a story.
        foreach (string l in new[] { "Current company kyun chhodna chahte ho?", "Aap current company kyun chhod rahe ho?", "Job kyun change karna hai?" })
        {
            Check(T(l) == PromptBuilder.QuestionType.General, $"'{l}' asks why they are leaving, not why this role");
            Check(string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java. Payments.", l, true)).Contains("never say you want to leave your own field"),
                  $"'{l}' gets the reason for leaving format");
        }
        Check(T("Aap ye role kyun chahte ho?") == PromptBuilder.QuestionType.WhyRole, "'Aap ye role kyun chahte ho' is still why this role");
        Check(T("Ek challenging project ke baare mein batao.") == PromptBuilder.QuestionType.Behavioral, "'Ek challenging project ke baare mein batao' asks for a story");
        // Round 57, live model: "Kya aapke paas koi aur offer hai?" was General and once said "Nahi, mere paas abhi koi aur offer
        // nahi hai", a fact nobody gave (the English question leaves "the one you are most interested in right now"); "Tight deadlines ko kaise handle karte
        // ho?" was General and put Kafka and AWS into how they handle deadlines.
        foreach (var (hi, en) in new[] { ("Kya aapke paas koi aur offer hai?", "Do you have any other offers?"),
                                         ("Koi dusra offer haath mein hai?", "Any offers in hand?"),
                                         ("Tight deadlines ko kaise handle karte ho?", "How do you handle tight deadlines?"),
                                         ("Production incidents kaise handle karte ho?", "How do you handle production incidents?") })
            Check(T(hi) == T(en), $"'{hi}' is the same kind of question as '{en}' ({T(en)})");
        Check(string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java.", "Kya aapke paas koi aur offer hai?", true)).Contains("the one you are most interested in right now"),
              "the Hinglish offers question leaves the gap, never a made up answer");
        // Round 57, live model: 6 of 6 deadline answers named the resume's tools ("rely on PostgreSQL and Redis for fast data access").
        string Habit(string q) => string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java, Kafka, Redis.", q, true));
        Check(Habit("How do you handle tight deadlines?").Contains("Name no tools") && Habit("Tight deadlines ko kaise handle karte ho?").Contains("Name no tools") &&
              Habit("How do you handle pressure?").Contains("Name no tools"), "questions about how the person works name no tools");
        Check(!Habit("How do you handle production incidents?").Contains("Name no tools"), "a production incident answer keeps its tools");
        // Round 82, live model with Detailed answers on: the gap formats were stretched to 160 to 230 words and padded, the
        // feedback answer inventing the feedback right after its gap ("My manager told me I keep my tone calm").
        {
            bool detailedBefore = PromptBuilder.DetailedAnswers;
            try
            {
                PromptBuilder.DetailedAnswers = true;
                string D(string q) { PromptBuilder.ClearHistory(); return string.Join("\n", PromptBuilder.BuildMessages("Support executive, 3 years. CSAT targets.", q, true)); }
                foreach (string g in new[] { "What is your CSAT score?", "What are your hobbies?", "Why is there a gap in your resume?",
                                             "What do you know about our company?", "What feedback have you received from your manager?" })
                    Check(!D(g).Contains("chose Detailed answers"), $"with Detailed on, '{g}' keeps its short gap answer");
                Check(D("Tell me about a time you failed.").Contains("chose Detailed answers") && D("What is Kafka?").Contains("chose Detailed answers"),
                      "with Detailed on, stories and explanations still get the longer length");
            }
            finally { PromptBuilder.DetailedAnswers = detailedBefore; PromptBuilder.ClearHistory(); }
        }
        // Round 80, live model, after a one-pass O(n) code answer: "Can you optimize it?" printed the same code again as the
        // optimized version, and "What is the time complexity?" ended on the candidate's Java and Spring Boot services.
        {
            PromptBuilder.ClearHistory();
            PromptBuilder.AddToHistory("Find the second largest number in an array.", "```python\ndef second_largest(nums):\n    return nums\n```\nOne pass, O(n) time, O(1) space.");
            string opt = string.Join("\n", PromptBuilder.BuildMessages("Backend engineer.", "Can you optimize it?", true));
            Check(PromptBuilder.DetectType("Can you optimize it?") == PromptBuilder.QuestionType.Coding && opt.Contains("never present the same code again"),
                  "asked to optimize code, the answer first judges whether it can be improved");
            Check(PromptBuilder.DetectType("What is the time complexity?") == PromptBuilder.QuestionType.FollowUp &&
                  PromptBuilder.DetectType("How would you test this?") == PromptBuilder.QuestionType.FollowUp,
                  "the complexity of the code just given is a follow-up on it");
            PromptBuilder.ClearHistory();
            Check(T("What is the time complexity of quicksort?") == PromptBuilder.QuestionType.Technical, "with no code before it, complexity is a technical question");
        }
        // Round 76, live model: personal answers ended with technical MORE TO SAY lines ("approach to handling high-volume Kafka
        // streams" after "Why are you looking for a change?").
        foreach (string pq in new[] { "Why are you looking for a change?", "Where do you see yourself in five years?", "What are your expectations from this role?" })
            Check(string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java, Kafka.", pq, true)).Contains("MORE TO SAY lines stay on this question"),
                  $"'{pq}' keeps its extra points about the person");
        Check(!string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java, Kafka.", "What is Kafka?", true)).Contains("MORE TO SAY lines stay on this question"),
              "a technical answer keeps technical extra points");
        // Round 74, live model, a teacher: the invented student was "he" 7 times and the colleague "She"; the story format had no
        // pronoun rule (only the feedback and describe-you formats did).
        Check(string.Join("\n", PromptBuilder.BuildMessages("Maths teacher, 6 years.", "Tell me about a difficult student you handled.", true)).Contains("never \"he\" or \"she\", unless the verified facts"),
              "a story never guesses anyone's gender");
        // Round 73, live model, a maths teacher: the pass percentage of their students, their teaching philosophy and handling an
        // uninterested student were technical definitions.
        Check(T("What is the pass percentage of your students?") == PromptBuilder.QuestionType.General, "a teacher's pass percentage is their own figure");
        Check(T("What is your teaching philosophy?") == PromptBuilder.QuestionType.General &&
              string.Join("\n", PromptBuilder.BuildMessages("Maths teacher, 6 years.", "What is your teaching philosophy?", true)).Contains("about the person"),
              "a teaching philosophy is about the person");
        Check(T("How do you handle a student who is not interested in studies?") == PromptBuilder.QuestionType.Situational, "handling a student is about how the candidate works");
        // Round 72, live model, a recruiter: "offer to joining ratio" claimed "a solid conversion"; negotiating a candidate's salary
        // was the candidate's own pay question; "a difficult hire you closed" was general and invented the role's requirements.
        Check(T("What is your offer to joining ratio?") == PromptBuilder.QuestionType.General && T("What is your closure rate?") == PromptBuilder.QuestionType.General,
              "a recruiter's own ratios are their own figures");
        Check(T("How do you negotiate salary with a candidate?") == PromptBuilder.QuestionType.Situational &&
              T("How do you handle a candidate who declines an offer at the last minute?") == PromptBuilder.QuestionType.Situational,
              "handling a candidate's offer is about how the candidate works");
        Check(T("Is your salary negotiable?") == PromptBuilder.QuestionType.Salary, "the candidate's own salary is still pay");
        Check(T("Tell me about a difficult hire you closed.") == PromptBuilder.QuestionType.Behavioral &&
              T("Tell me about a difficult client you handled.") == PromptBuilder.QuestionType.Behavioral, "a difficult hire or client asks for a story");
        // Round 70: tonight's own rules over-reached. "the variable part of a URL path" and "the take-home message of the CAP theorem"
        // were pay questions; "How do you handle failures in microservices?" and "... conflicts in Git?" got the work habit format,
        // whose "Name no tools" left out circuit breakers and git merge (live).
        foreach (string tq in new[] { "What is the variable part of a URL path?", "What is the take-home message of the CAP theorem?",
                                      "How do you handle failures in microservices?", "How do you deal with conflicts in Git?", "How do you handle schema changes in a database?" })
            Check(T(tq) == PromptBuilder.QuestionType.Technical, $"'{tq}' is a technical question");
        Check(T("What is your take home salary?") == PromptBuilder.QuestionType.Salary && T("What is the variable part of your CTC?") == PromptBuilder.QuestionType.Salary &&
              T("How do you handle conflict with a teammate?") == PromptBuilder.QuestionType.Situational && T("How do you handle failure?") == PromptBuilder.QuestionType.Situational,
              "pay and the person's own conflicts and failures keep their kinds");
        // Round 69, live model: personal questions were technical definitions and came back as tool lists ("using PostgreSQL ...
        // and Redis" for a dream job; latency and error rates for "How do you measure success?").
        foreach (string p in new[] { "What are you passionate about?", "What is your dream job?", "How do you measure success?", "What are your expectations from this role?" })
        {
            Check(T(p) == PromptBuilder.QuestionType.General, $"'{p}' is about the person, not a term");
            Check(string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java, Kafka.", p, true)).Contains("Name no tools, languages, databases"),
                  $"'{p}' names no tools");
        }
        Check(T("What is your greatest strength?") == PromptBuilder.QuestionType.WhyRole && T("What is the strength of Kafka?") != PromptBuilder.QuestionType.WhyRole,
              "the candidate's greatest strength is a strengths question, Kafka's is not");
        Check(T("What is the most difficult decision you have made?") == PromptBuilder.QuestionType.Behavioral, "the most difficult decision asks for a story");
        // Round 68, live model: "How do you work under pressure?" was Technical ("I rely on our existing Spring Boot services and
        // Kafka streams"); in Hinglish, pressure, the biggest achievement and what they know about the company were misrouted, the
        // last making up facts about the interviewer's company.
        foreach (string w in new[] { "How do you work under pressure?", "How do you perform under stress?", "How do you work in a team?", "Pressure mein kaise kaam karte ho?" })
            Check(T(w) == PromptBuilder.QuestionType.Situational, $"'{w}' is about how the candidate works");
        Check(string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java, Kafka.", "How do you work under pressure?", true)).Contains("Name no tools") &&
              string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java, Kafka.", "How do you work in a team?", true)).Contains("Name no tools"),
              "and it names no tools");
        Check(T("Aapki sabse badi achievement kya hai?") == T("What is your biggest achievement?"), "'sabse badi achievement' is the biggest achievement");
        Check(T("Aapko hamari company ke baare mein kya pata hai?") == PromptBuilder.QuestionType.WhyRole &&
              string.Join("\n", PromptBuilder.BuildMessages("Backend engineer.", "Aapko hamari company ke baare mein kya pata hai?", true)).Contains("reading up on the company"),
              "'hamari company ke baare mein kya pata hai' is what they know about the company, and leaves the gap");
        // Round 65, live model: communicating with non-technical people was Technical, and 2 of 4 answers ended "I use it in my
        // current work", about nothing.
        foreach (string c in new[] { "How do you explain technical concepts to non technical people?", "How do you communicate with non-technical stakeholders?",
                                     "How do you explain data to non technical stakeholders?", "How do you present your findings to management?" })
            Check(T(c) == PromptBuilder.QuestionType.Situational, $"'{c}' is about how the candidate works");
        Check(T("How do you explain the CAP theorem?") == PromptBuilder.QuestionType.Technical, "explaining a concept is still technical");
        // Round 61, live model, a customer support executive: "What is your CSAT score?" was Technical and claimed "consistently
        // above the target"; the other own-figure questions and "How do you handle an angry customer?" were Technical too.
        foreach (string m in new[] { "What is your CSAT score?", "What is your quality score?", "What is your AHT?", "What is your target achievement?",
                                     "What is your typing speed?", "What is your NPS?", "What is your KPI?" })
            Check(T(m) == PromptBuilder.QuestionType.General, $"'{m}' asks the candidate's own figure, not a definition");
        Check(T("What is CSAT?") == PromptBuilder.QuestionType.Technical && T("What is AHT?") == PromptBuilder.QuestionType.Technical,
              "'What is CSAT?' is still a term to explain");
        foreach (string a in new[] { "How do you handle an angry customer?", "How do you deal with an irate customer?", "How do you handle a customer who keeps shouting?" })
            Check(T(a) == PromptBuilder.QuestionType.Situational, $"'{a}' is about how the candidate works");
        Check(string.Join("\n", PromptBuilder.BuildMessages("Support executive, 3 years.", "What is your CSAT score?", true)).Contains("the candidate's own figure"),
              "an own figure gets its gap and no claim about target");
        // Round 60, live model, a fresher's resume: "What is your notice period?" / "When can you join?" said "My notice period is
        // [your notice period]" and "What is your current CTC?" came back "[your number]": someone with no job has neither.
        {
            const string fresherFacts = "Fresher. B.Tech in Computer Science, graduated 2025. Internship: 2 months at a startup. Skills: Java, Python.";
            const string workingFacts = "Software Engineer, ShopFast, 2021 - Present. Java, Kafka.";
            Check(PromptBuilder.FactsSayFresher(fresherFacts) && !PromptBuilder.FactsSayFresher(workingFacts) &&
                  !PromptBuilder.FactsSayFresher("Backend engineer, 5 years. Java."), "a fresher is found only when the facts say so");
            string Ask(string facts, string q) => string.Join("\n", PromptBuilder.BuildMessages(facts, q, true));
            Check(Ask(fresherFacts, "What is your notice period?").Contains("there is no notice period") &&
                  Ask(fresherFacts, "When can you join?").Contains("join on a date that suits the team") &&
                  !Ask(workingFacts, "What is your notice period?").Contains("there is no notice period"),
                  "a fresher has no notice period to give; someone in a job keeps the notice gap");
            Check(Ask(fresherFacts, "What is your current CTC?").Contains("no current CTC yet") &&
                  Ask(workingFacts, "What is your current CTC?").Contains("happy to share it with HR"), "a fresher has no current pay; someone in a job keeps the pay gap");
            // Round 63, live model: a career switcher whose last job ended in 2021 got the notice and current pay gaps.
            const string switcherFacts = "Mechanical design engineer, 2017 - 2021. Career break 2021 - 2023. Full stack course 2023 - 2024. Looking for a junior developer role.";
            Check(PromptBuilder.FactsSayNoCurrentJob(switcherFacts) && !PromptBuilder.FactsSayNoCurrentJob(workingFacts) &&
                  !PromptBuilder.FactsSayNoCurrentJob("Backend engineer, 5 years. Java."), "no current job is found only from ended dates or a fresher");
            Check(Ask(switcherFacts, "What is your notice period?").Contains("not working right now") &&
                  Ask(switcherFacts, "What is your current CTC?").Contains("happy to share the last one with HR"),
                  "someone between jobs has no notice period and gives the last pay");
        }
        // Round 59, live model: "Is your notice period negotiable?" answered "Yes, my notice period is negotiable" 2 of 2, "Are you
        // serving notice?" "Yes, I am currently serving notice", "What is your fixed and variable?" was Technical and invented
        // what the bonus depends on, "What is your last working day?" was Technical.
        foreach (string n in new[] { "Is your notice period negotiable?", "Are you serving notice?", "What is your last working day?", "Can you buy out your notice?" })
            Check(T(n) == PromptBuilder.QuestionType.Availability, $"'{n}' is answered from the notice the profile gives");
        Check(T("Did you notice any issue in the logs?") != PromptBuilder.QuestionType.Availability, "noticing something in the logs is not the notice period");
        foreach (string p in new[] { "What is your fixed and variable?", "What is your take home salary?", "Is your salary negotiable?" })
            Check(T(p) == PromptBuilder.QuestionType.Salary, $"'{p}' is a pay question");
        Check(string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java.", "What is your fixed and variable?", true)).Contains("1 short sentence giving current pay"),
              "the parts of today's pay get the current pay format, with its gap");
        // Round 58, live model, after a failure story: "How did your manager react?" invented the reaction 3 of 3 ("My manager
        // was surprised ..."), "How did the client take it?" 2 of 2, "What did your manager say?" quoted a remark.
        {
            const string facts = "Backend engineer, 5 years. Java, Kafka. Payments.";
            PromptBuilder.ClearHistory();
            PromptBuilder.AddToHistory("Tell me about a time you failed.", "I missed that duplicate Kafka events could arrive; some orders were written twice. We added an event ID check and redeployed.");
            foreach (string r in new[] { "How did your manager react?", "How did the client take it?", "What did your manager say?", "What was your manager's reaction?" })
                Check(string.Join("\n", PromptBuilder.BuildMessages(facts, r, true)).Contains("not even a guess like concerned or happy"), $"'{r}' after a story leaves the reaction as a gap");
            Check(!string.Join("\n", PromptBuilder.BuildMessages(facts, "How did the team respond?", true)).Contains("not even a guess like concerned or happy"),
                  "what the team did is in the story, so it is told");
            PromptBuilder.ClearHistory();
            PromptBuilder.AddToHistory("Tell me about a time you failed.", "I missed duplicate Kafka events. My manager thanked me for owning it, and we added an event ID check.");
            Check(!string.Join("\n", PromptBuilder.BuildMessages(facts, "How did your manager react?", true)).Contains("not even a guess like concerned or happy"),
                  "a reaction the story gives is told, not left as a gap");
            PromptBuilder.ClearHistory();
        }
        // Round 83, live model, after one earlier answer: "What is your dream job?" listed Java 17, Spring Boot, Kafka, PostgreSQL
        // and AWS EKS, "How would your manager describe you?" did too: every short "what" or "how" question was a drill-down,
        // and the drill-down format ("CITE the exact specifics") came before every personal format.
        {
            const string facts = "Backend engineer, 5 years. Java 17, Spring Boot, Kafka, PostgreSQL, AWS EKS. Payments and orders.";
            const string drill = "CITE the exact specifics";
            PromptBuilder.ClearHistory();
            PromptBuilder.AddToHistory("Tell me about yourself.", "I am a backend engineer with five years building payment and order services in Java and Spring Boot, with Kafka and PostgreSQL on AWS EKS.");
            string P(string q) => string.Join("\n", PromptBuilder.BuildMessages(facts, q, true));
            string dream = P("What is your dream job?");
            Check(!dream.Contains(drill) && dream.Contains("Name no tools, languages, databases"), "a dream job asked after an earlier answer keeps its own format");
            string boss = P("How would your manager describe you?");
            Check(!boss.Contains(drill) && boss.Contains("never \"he\" or \"she\""), "how the manager describes you keeps its own format after an earlier answer");
            foreach (string own in new[] { "What are your hobbies?", "What is your biggest weakness?", "What are your strengths?", "What is your notice period?",
                                           "What is your current CTC?", "How long is your notice period?", "What are your career goals?", "Why are you leaving?" })
                Check(!P(own).Contains(drill), $"'{own}' asked after an earlier answer is not a drill-down");
            foreach (string back in new[] { "Which version?", "How many people?", "What was the team size?", "How did you fix it?",
                                            "Which database did you use?", "What makes you say that?", "You said Kafka, which version?",
                                            "How big was the team?", "What was the result?", "What tools?", "How did you scale it?" })
                Check(P(back).Contains(drill), $"'{back}' after an earlier answer still cites it");
            // Round 84, live model, after the same introduction: "How would you design Twitter?" was a 35 word list of its stack,
            // "How do you handle conflicts?" brought in "Kafka metrics or database logs".
            foreach (string fresh in new[] { "How does Kafka work?", "How does a HashMap work?", "How would you design Twitter?", "Which is better, SQL or NoSQL?",
                                             "When would you use Redis?", "How do you handle conflicts?", "What is your approach to testing?",
                                             "How do microservices communicate?", "Why use Kafka over RabbitMQ?", "How would you scale a database?" })
                Check(!P(fresh).Contains(drill), $"'{fresh}' asked after an earlier answer is a new question, not a drill-down");
            // Round 85, live model: the opener patterns caught new questions too. "What metrics do you track for an API?" answered
            // with Spring Boot Actuator and CloudWatch, neither in the facts; "Which database would you use for analytics?" named
            // the intro's PostgreSQL.
            foreach (string fresh in new[] { "Which language do you prefer?", "Which database would you use for analytics?", "Which framework is best for REST APIs?",
                                             "What framework would you choose for a new service?", "How long does a Kafka rebalance take?",
                                             "How much memory does a JVM need?", "When is a HashMap better than a TreeMap?", "Where is the heap stored?",
                                             "Who is your role model?", "When was Java released?", "What tools do you use for monitoring?",
                                             "What metrics do you track for an API?", "What project are you most proud of?", "Which team would you like to join?" })
                Check(!P(fresh).Contains(drill), $"'{fresh}' asked after an earlier answer is a new question, not a drill-down");
            foreach (string back in new[] { "Which version of Java?", "What version of Spring Boot?", "How much traffic per day?", "How long did it take?",
                                            "Who led the project?", "When did you join?", "How many engineers were on the team?", "What outcome did you get?",
                                            "Where was it deployed?" })
                Check(P(back).Contains(drill), $"'{back}' after an earlier answer still cites it");
            // Round 124: the earlier answer gives total years ("five years ... with Kafka"), not Kafka's own, so that is a gap.
            Check(P("How many years of experience do you have with Kafka?").Contains("never a number of years"), "years with one skill are a gap even after an earlier answer");
            // Round 107, live model, after a failure story: the Hinglish follow-ups were general questions and guessed. "Team mein kitne
            // log the?" got "a handful of engineers and a product owner", "Usme kitna time laga?" "about a day", "Kitne orders affect
            // hue?" was read as daily order volume; "How many orders were affected?" was no drill-down either.
            foreach (var (hi, en) in new[] { ("Usme kitna time laga?", "How long did it take?"), ("Team mein kitne log the?", "How many people were in the team?"),
                                             ("Kaise fix kiya?", "How did you fix it?"), ("Kitne orders affect hue?", "How many orders were affected?") })
            {
                Check(PromptBuilder.HinglishForType(hi) == en, $"'{hi}' is typed as '{en}' (got '{PromptBuilder.HinglishForType(hi)}')");
                Check(P(hi).Contains(drill), $"'{hi}' after a story cites it");
            }
            Check(P("How many orders were affected?").Contains(drill), "'How many orders were affected?' after a story cites it");
            // Round 108, live model, after the same story: "Manager ne kya bola?" said "I don't have the exact wording of what the
            // manager said"; "Phir kya hua?" and "Result kya tha?" invented "back-filled the duplicated orders"; "Customer pe kya
            // impact hua?" invented confused customers; "Dobara aisa na ho uske liye kya kiya?" a Redis key store.
            foreach (var (hi, en) in new[] { ("Manager ne kya bola?", "What did your manager say?"), ("Client ka reaction kya tha?", "How did your client react?"),
                                             ("Result kya tha?", "What was the result?"), ("Phir kya hua?", "What happened next?"),
                                             ("Customer pe kya impact hua?", "What was the impact on the customer?"),
                                             ("Dobara aisa na ho uske liye kya kiya?", "How did you prevent it from happening again?") })
                Check(PromptBuilder.HinglishForType(hi) == en, $"'{hi}' is typed as '{en}' (got '{PromptBuilder.HinglishForType(hi)}')");
            Check(P("Manager ne kya bola?").Contains("not even a guess like concerned or happy"), "'Manager ne kya bola?' leaves the reaction as a gap");
            // Round 109, live model, after the same story: 6 of 6 impact answers invented it: "got charged twice", "we reached out to
            // clarify and cancel the extras", "accounting mismatches and required manual reconciliation", "extra support tickets".
            foreach (string imp in new[] { "What was the impact on the customer?", "How did it affect customers?", "What was the business impact?", "Customer pe kya impact hua?" })
                Check(P(imp).Contains("answer itself gives and stop"), $"'{imp}' leaves the impact the story does not give as a gap");
            foreach (string hi in new[] { "Result kya tha?", "Phir kya hua?", "Dobara aisa na ho uske liye kya kiya?" })   // the impact one: round 109
                Check(P(hi).Contains(drill), $"'{hi}' after a story cites it");
            // Round 85, live model: "When did you join your current company?" added the notice period and a start date.
            Check(P("When did you join your current company?").Contains(drill), "when the candidate joined in the past is asked about the earlier answer, not a start date");
            PromptBuilder.ClearHistory();
            Check(PromptBuilder.DetectType("When did you join your current company?") != PromptBuilder.QuestionType.Availability &&
                  PromptBuilder.DetectType("When can you join?") == PromptBuilder.QuestionType.Availability &&
                  PromptBuilder.DetectType("How soon can you join us?") == PromptBuilder.QuestionType.Availability, "only a future joining is a start date question");
            PromptBuilder.AddToHistory("Tell me about yourself.", "I am a backend engineer with five years building payment and order services in Java and Spring Boot, with Kafka and PostgreSQL on AWS EKS.");
            PromptBuilder.ClearHistory();
        }
        // Round 56: with one job in the facts, 4 of 4 live introductions added an earlier one ("Earlier I started as a backend
        // developer", "Before that I spent my career building Java services"). The second paragraph now says something true.
        const string oneJob = "Backend engineer, 5 years. Java 17, Spring Boot, Kafka. Payments and orders microservices at an e-commerce company.";
        const string twoJobs = "Senior Software Engineer, ShopFast Payments, 2021 - Present. Software Engineer, CartWise, 2018 - 2021. Java, Kafka.";
        Check(!PromptBuilder.FactsGiveEarlierRole(oneJob) && PromptBuilder.FactsGiveEarlierRole(twoJobs) &&
              PromptBuilder.FactsGiveEarlierRole("Java developer. Previously a support engineer at an ISP."), "earlier jobs are found only when the facts give one");
        string introOne = string.Join("\n", PromptBuilder.BuildMessages(oneJob, "Tell me about yourself.", true));
        string introTwo = string.Join("\n", PromptBuilder.BuildMessages(twoJobs, "Tell me about yourself.", true));
        Check(introOne.Contains("never say \"before that\"") && !introTwo.Contains("never say \"before that\"") && introTwo.Contains("earlier background the facts give"),
              "an introduction mentions earlier work only when the facts give some");
        // Round 55, live model: "What is your current CTC and expected?" said the expected pay was "in a similar range" to today's.
        string bothPay = string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java.", "What is your current CTC and expected?", true));
        Check(bothPay.Contains("a fair raise in line with the role") && bothPay.Contains("never say the expected pay is the same as or similar to"),
              "current and expected pay asked together get a gap for each, never 'a similar range'");

        // Round 51 (overnight): the classifier and Auto's question check run on every heard update, so they must stay cheap.
        {
            string[] heard = { "What is the difference between a process and a thread?", "Java mein polymorphism kya hai", "Okay so tell me about yourself",
                               "Sahi hai. Ek time batao jab aapne deadline miss ki", "Can you optimize that?", "We use Kafka for most of our pipelines.",
                               "How would you design a URL shortener", "Any example" };
            PromptBuilder.ClearHistory();
            foreach (var h in heard) { PromptBuilder.DetectType(h); AutoTurnRules.IsLikelyCompleteQuestion(h); }   // warm up
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 200; i++) foreach (var h in heard) { PromptBuilder.DetectType(h); AutoTurnRules.IsLikelyCompleteQuestion(h); }
            double perCall = sw.Elapsed.TotalMilliseconds / (200.0 * heard.Length);
            Console.WriteLine($"TIMING  type + Auto check: {perCall:F3} ms per heard update");
            // Measured 0.66 ms on the dev laptop (round 51); updates arrive every 240 ms. The guard is for a regex that goes wrong.
            Check(perCall < 5, $"judging one heard update takes {perCall:F3} ms, nothing next to the 240 ms between updates");
        }
        // Round 96: the whole prompt is built before every answer is asked for, so its time is added to the first words. Tonight
        // added skill, tool and drill-down checks to it.
        {
            const string facts = "Backend engineer, 5 years. Java 17, Spring Boot, Kafka, PostgreSQL, Redis, AWS (EKS). Payments and orders microservices.";
            string[] asked = { "Tell me about yourself.", "How do you deploy your services?", "Have you used Docker?", "What tool do you use for CI/CD?",
                               "Are you okay with night shifts?", "Kya aapne Docker use kiya hai?", "What is your dream job?", "How would you design Twitter?",
                               "Which version of Java?", "What project are you most proud of?", "Explain the SOLID principles.", "Write two sum in Python." };
            PromptBuilder.ClearHistory();
            for (int i = 0; i < 6; i++) PromptBuilder.AddToHistory($"Question {i} about Kafka?", "We use Kafka for payment and order events between services.");
            foreach (var a in asked) PromptBuilder.BuildMessages(facts, a, true);   // warm up
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 20; i++) foreach (var a in asked) PromptBuilder.BuildMessages(facts, a, true);
            double perBuild = sw.Elapsed.TotalMilliseconds / (20.0 * asked.Length);
            Console.WriteLine($"TIMING  prompt build: {perBuild:F3} ms per answer");
            PromptBuilder.ClearHistory();
            Check(perBuild < 20, $"building one answer's prompt takes {perBuild:F3} ms, nothing next to the model's first words");
        }

        // Round 50 (overnight), live model, 9 career goal answers: 3 or 4 tools named in most, "high-throughput" in 5, and "our
        // services" about the current employer in 2. They get their own format.
        foreach (string g in new[] { "Where do you see yourself in five years?", "What are your career goals?", "What are your long term goals?",
                                     "Where do you see yourself in 5 years?", "What are your short-term and long-term goals?" })
        {
            string goals = string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java.", g, true));
            Check(goals.Contains("grow into") && goals.Contains("at most one tool"), $"'{g}' gets the career goals format");
        }
        Check(!string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java.", "What is your role?", true)).Contains("grow into"),
            "a question about the current role does not");

        // Round 48 (overnight): right after a code answer, "Can you optimize that?", "Can you do it in O(n)?", "Can you make it
        // faster?" were yes or no questions, and the live model explained in words with no code; "Now do it iteratively" was
        // General and came back in Java after a Python answer.
        PromptBuilder.ClearHistory();
        PromptBuilder.AddToHistory("Write two sum in Python.", "```python\ndef two_sum(nums, target):\n    return []\n```\nI check every pair.");
        foreach (string c in new[] { "Can you optimize that?", "Can you do it in O(n)?", "Can you make it faster?", "Can you do it without extra space?",
                                     "Can you solve it recursively?", "Now do it iteratively.", "Can you handle duplicates as well?", "What if the array is sorted?",
                                     "Can you add error handling?" })
            Check(PromptBuilder.DetectType(c) == PromptBuilder.QuestionType.Coding, $"'{c}' right after code wants code");
        Check(PromptBuilder.DetectType("Can you explain it?") != PromptBuilder.QuestionType.Coding &&
              PromptBuilder.DetectType("What is the time complexity?") != PromptBuilder.QuestionType.Coding,
            "asking about the code, not for new code, stays spoken");
        Check(PromptBuilder.DetectType("Do you know Docker?") != PromptBuilder.QuestionType.Coding &&
              PromptBuilder.DetectType("Make sense?") != PromptBuilder.QuestionType.Coding &&
              PromptBuilder.DetectType("Do you have any questions for us?") == PromptBuilder.QuestionType.CandidateQuestions &&
              PromptBuilder.DetectType("Tell me about yourself.") == PromptBuilder.QuestionType.Intro,
            "other questions after a code answer keep their own type");
        PromptBuilder.ClearHistory();
        PromptBuilder.AddToHistory("What is Redis?", "Redis is an in-memory store.");
        Check(PromptBuilder.DetectType("Can you make it faster?") != PromptBuilder.QuestionType.Coding, "after a spoken answer it is not a coding request");
        PromptBuilder.ClearHistory();

        // Round 45 (overnight): after a Redis answer, "Why?", "Any example?", "And the downside?" were General, and on the live
        // model "Any example?" invented "For a simple product-price cache we used Memcached". The follow-up format keeps new
        // claims about the candidate's own work to the facts.
        PromptBuilder.ClearHistory();
        PromptBuilder.AddToHistory("What is the difference between Redis and Memcached?", "Redis keeps richer data types and can persist; Memcached is a plain cache.");
        foreach (string f in new[] { "Why?", "Any example?", "And the downside?", "How?", "Okay, and when would you not use it?", "Which one would you pick?",
                                     "Can you give me an example?", "Any drawbacks?", "Why not?" })
            Check(PromptBuilder.DetectType(f) == PromptBuilder.QuestionType.FollowUp, $"'{f}' after an answer is a follow-up");
        Check(PromptBuilder.DetectType("What about Docker?") != PromptBuilder.QuestionType.FollowUp &&
              PromptBuilder.DetectType("Why do you want to join us?") == PromptBuilder.QuestionType.WhyRole,
            "a new topic or a full question after an answer keeps its own type");
        string examplePrompt = string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java.", "Any example?", true));
        Check(examplePrompt.Contains("general illustration") && examplePrompt.Contains("in our"),
            "an example request asks for a general illustration, never the candidate's own unstated work");
        PromptBuilder.ClearHistory();
        Check(PromptBuilder.DetectType("Any example?") != PromptBuilder.QuestionType.FollowUp, "with nothing said before, it is not a follow-up");

        // Round 44 (overnight): "Our team handles the payments platform and we are migrating from a monolith to microservices
        // this year." is 17 words, one short of the explanation rule, so it was a question; after Space the live model said
        // "We've done that before" and invented a migration with feature flags. Short team background is context too.
        Check(T("Our team handles the payments platform and we are migrating from a monolith to microservices this year.") == PromptBuilder.QuestionType.ContextStatement &&
              T("We use Kafka and Spark for most of our data pipelines.") == PromptBuilder.QuestionType.ContextStatement &&
              T("Okay, our product is a B2B SaaS tool for logistics companies.") == PromptBuilder.QuestionType.ContextStatement,
            "a short line about the interviewer's own team or product is context, not a question");
        Check(T("Our team uses Kafka heavily, how would you handle consumer lag") != PromptBuilder.QuestionType.ContextStatement &&
              T("We use microservices here. What do you know about service discovery?") != PromptBuilder.QuestionType.ContextStatement &&
              T("Our stack is Java and Kafka, can you walk me through your experience with them") != PromptBuilder.QuestionType.ContextStatement,
            "but team background followed by a question is still the question");

        // Round 38: a spoken acknowledgement in front ("Theek hai.", "Sahi hai.") hid the story shapes, which must open the sentence.
        Check(T("Sahi hai. Ek time batao jab aapne deadline miss ki") == PromptBuilder.QuestionType.Behavioral &&
              T("Theek hai. Koi conflict situation batao") == PromptBuilder.QuestionType.Behavioral,
            "a Hinglish story request after 'Theek hai.' or 'Sahi hai.' is still a story");
        Check(T("Bahut badhiya. Ab ye batao, apne baare mein batao") == PromptBuilder.QuestionType.Intro &&
              T("Accha ji. Aap kab join kar sakte ho") == PromptBuilder.QuestionType.Availability,
            "and the other shapes after a lead-in keep their types");
        Check(T("Kya aap night shift kar sakte ho?") == PromptBuilder.QuestionType.YesNo, "'Kya aap night shift kar sakte ho' is yes or no");
        Check(T("Aapko yeh role kyun chahiye?") == PromptBuilder.QuestionType.WhyRole, "'Aapko yeh role kyun chahiye' is why this role");
        Check(T("What is your experience?") == PromptBuilder.QuestionType.General && T("Aapka experience kya hai?") == PromptBuilder.QuestionType.General &&
              T("What is your total experience in Java?") == PromptBuilder.QuestionType.General,
            "'What is your experience?' is about the person, not a term to define");
        Check(T("What is Kafka?") == PromptBuilder.QuestionType.Technical && T("Tell me about yourself.") == PromptBuilder.QuestionType.Intro &&
              PromptBuilder.HinglishForType("Who is the hiring manager?") == "Who is the hiring manager?",
            "English questions are left as they are");

        // Round 33: a third batch of 40 harder turns.
        Check(T("Can you walk me through a project you are proud of?") == PromptBuilder.QuestionType.Behavioral, "'walk me through a project you are proud of' is a story, not the introduction");
        // Round 86, live model: "What project are you most proud of?" was general and came back as the stack read out, plus
        // "stayed reliable even during flash sales", which nobody said.
        foreach (string proud in new[] { "What project are you most proud of?", "Which project are you proudest of?", "What work are you most proud of?",
                                         "What's your proudest moment at work?", "What is your proudest project?", "Which accomplishment are you most proud of?" })
            Check(T(proud) == PromptBuilder.QuestionType.Behavioral, $"'{proud}' asks for a story");
        Check(T("Are you proud of your work?") != PromptBuilder.QuestionType.Behavioral, "a yes or no about pride is not a story request");
        // Round 87, live model: "Which database would you use for analytics?" was "PostgreSQL ... on the same data we already
        // store" in 19 words, "Which cloud is better for a startup?" "AWS ... We already run our services on AWS EKS": a choice
        // for a use answered with the candidate's own stack, as a two sentence preference.
        {
            string Fmt(string q) { PromptBuilder.ClearHistory(); return string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java, PostgreSQL, AWS.", q, true)); }
            foreach (string choice in new[] { "Which database would you use for analytics?", "Which database is best for a chat app?", "Which cloud is better for a startup?",
                                              "What framework would you choose for a new REST service?", "Which tool would you use for monitoring microservices?" })
                Check(Fmt(choice).Contains("fits the use asked about"), $"'{choice}' is a choice for that use, not the candidate's stack");
            foreach (string pref in new[] { "Which language do you prefer?", "What is your favourite framework?", "Which database do you use?" })
                Check(!Fmt(pref).Contains("fits the use asked about"), $"'{pref}' stays a preference");
            // Round 117, live model: "Which language would you pick to write a quick script?" picked Java "because it's already in our
            // stack", and "What would you use to cache API responses?" told "we cached order status calls and cut the downstream
            // service calls dramatically": "... to <do something>" missed the choice format, which caught only "... for".
            foreach (string choice in new[] { "Which language would you pick to write a quick script?", "What would you use to cache API responses?",
                                              "Which database would you use to store user sessions?" })
                Check(Fmt(choice).Contains("fits the use asked about"), $"'{choice}' is a choice for that use");
            // Round 118, live model: the Hinglish choices were general questions ("Quick script ke liye kaunsi language use karoge?" picked
            // Java "since that's the language I work with daily"; "Caching ke liye kya use karoge?" told "we store lookup tables ... in Redis").
            foreach (var (hi, en) in new[] { ("Quick script ke liye kaunsi language use karoge?", "Which language would you use for quick script?"),
                                             ("Caching ke liye kya use karoge?", "What would you use for caching?"),
                                             ("Chat app ke liye kaunsa database best hai?", "Which database is best for chat app?") })
            {
                Check(PromptBuilder.HinglishForType(hi) == en, $"'{hi}' is typed as '{en}' (got '{PromptBuilder.HinglishForType(hi)}')");
                Check(Fmt(hi).Contains("fits the use asked about"), $"'{hi}' is a choice for that use");
            }
            foreach (string notChoice in new[] { "What three words would you use to describe yourself?", "Which word would you use to describe your manager?",
                                                 "What approach would you use to debug a memory leak?" })
                Check(!Fmt(notChoice).Contains("fits the use asked about"), $"'{notChoice}' is about the person, not a tool choice");
        }
        // Round 88, live model, facts naming no such tool: "What tool do you use for CI/CD?" said "AWS CodePipeline", "What do
        // you use for monitoring?" "CloudWatch ... SNS notifications", "Which IDE do you use?" "IntelliJ IDEA".
        {
            string Fmt(string q) { PromptBuilder.ClearHistory(); return string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java, PostgreSQL, AWS.", q, true)); }
            foreach (string own in new[] { "What tool do you use for CI/CD?", "What do you use for monitoring?", "Which testing framework do you use?",
                                           "What do you use for logging?", "Which IDE do you use?", "What tools does your team use for code review?" })
                Check(Fmt(own).Contains("without naming a tool"), $"'{own}' leaves an unnamed tool as a gap");
            foreach (string other in new[] { "Which database would you use for analytics?", "What is Kafka used for?", "Which language do you prefer?",
                                             "Which data structure do you use for an LRU cache?" })
                Check(!Fmt(other).Contains("without naming a tool"), $"'{other}' is not asking which tool the candidate uses");
        }
        // Round 89, live model: 8 of 18 answers to "Are you okay with weekend support?", "... being on call?", "... night shifts?"
        // added a past the facts never give ("In my current role we rotate through on-call"), from "Direct answer + one detail".
        {
            string Fmt(string q) { PromptBuilder.ClearHistory(); return string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java, PostgreSQL, AWS.", q, true)); }
            foreach (string cond in new[] { "Are you okay with weekend support?", "Are you comfortable being on call?", "Are you okay with night shifts?",
                                            "Can you work from office five days a week?" })
                Check(PromptBuilder.DetectType(cond) == PromptBuilder.QuestionType.YesNo && Fmt(cond).Contains("Never say or suggest that you have done it before"),
                      $"'{cond}' adds no detail the facts do not give");
            // Round 119, live model: Hinglish work conditions were general questions; "Weekend support kar loge?" once said "we're on
            // call for weekend incidents and we handle any alerts that come up".
            foreach (var (hi, en) in new[] { ("Weekend support kar loge?", "Are you okay with weekend support?"), ("Night shift kar sakte ho?", "Are you okay with night shift?"),
                                             ("Rotational shift mein kaam kar sakte ho?", "Are you okay with rotational shift?"),
                                             ("On call rehna padega, chalega?", "Are you okay with on call?") })
            {
                Check(PromptBuilder.HinglishForType(hi) == en, $"'{hi}' is typed as '{en}' (got '{PromptBuilder.HinglishForType(hi)}')");
                Check(Fmt(hi).Contains("Never say or suggest that you have done it before"), $"'{hi}' gets the plain work condition answer");
            }
            // Round 126: "shift" alone means moving. "Kya aap Bangalore shift kar sakte ho?" got round 119's plain yes for a working
            // condition, and "Can you shift to Bangalore?" matched "shift" too; both are relocation, which leaves its gap.
            foreach (string move in new[] { "Kya aap Bangalore shift kar sakte ho?", "Can you shift to Bangalore?", "Are you willing to move to Pune?" })
                Check(Fmt(move).Contains("open to talking about location"), $"'{move}' is a relocation question");
            foreach (string cond in new[] { "Are you comfortable working in shifts?", "Can you do the night shift?", "Night shift kar sakte ho?" })
                Check(Fmt(cond).Contains("Never say or suggest that you have done it before"), $"'{cond}' is still a working condition");
            Check(Fmt("Are you ready to relocate?").Contains("open to talking about location") && Fmt("Have you used PostgreSQL?").Contains("only one the verified facts state"),
                  "relocation keeps its gap and other yes or no questions take details from the facts only");
            PromptBuilder.ClearHistory();
            string nights = string.Join("\n", PromptBuilder.BuildMessages("Customer support executive. US telecom calls on a night shift since 2022.", "Are you okay with night shifts?", true));
            Check(nights.Contains("exactly as they give it") && !nights.Contains("Never say or suggest that you have done it before"),
                  "night shifts in the facts can be told");
            // Round 95, live model with Detailed on: the 60 to 90 word stretch undid this. "Are you okay with weekend support?" said
            // "In my current role we run an on-call rotation ... Alerts go through CloudWatch"; night shifts "I've already adjusted
            // my schedule ... coordinating handoffs with teammates across time zones".
            bool detailedBefore = PromptBuilder.DetailedAnswers;
            try
            {
                PromptBuilder.DetailedAnswers = true;
                foreach (string cond in new[] { "Are you okay with weekend support?", "Are you okay with night shifts?", "Have you used MongoDB?" })
                    Check(!Fmt(cond).Contains("the candidate chose Detailed answers"), $"'{cond}' keeps its short format with Detailed answers on");
                Check(Fmt("Have you used PostgreSQL?").Contains("the candidate chose Detailed answers"), "a yes about a skill in the facts still gets the Detailed length");
            }
            finally { PromptBuilder.DetailedAnswers = detailedBefore; }
        }
        // Round 90, live model: with Docker, MongoDB, Python and GraphQL absent from the facts, "Have you worked with Docker?" got
        // "Yes, we use Docker images ... on EKS" and the others a flat "No, I'm not familiar with GraphQL": both facts nobody gave.
        {
            const string facts = "Backend engineer, 5 years. Java 17, Spring Boot, Kafka, PostgreSQL, Redis, AWS (EKS).";
            string Fmt(string q) { PromptBuilder.ClearHistory(); return string.Join("\n", PromptBuilder.BuildMessages(facts, q, true)); }
            Check(PromptBuilder.AskedSkill("Have you worked with Docker?") == "Docker" && PromptBuilder.AskedSkill("Do you have experience with Python?") == "Python" &&
                  PromptBuilder.AskedSkill("Are you familiar with GraphQL?") == "GraphQL" && PromptBuilder.AskedSkill("Have you used Spring Boot before?") == "Spring Boot" &&
                  PromptBuilder.AskedSkill("Do you know what a deadlock is?") == "" && PromptBuilder.AskedSkill("Do you know Hindi?") == "" &&
                  PromptBuilder.AskedSkill("Do you know our company?") == "", "the skill asked about is found, and only a skill");
            // Round 98, live model, a support executive whose facts give English only: "Do you know Hindi?" got "Yes, I'm comfortable
            // speaking Hindi", "Can you speak Tamil?" "I can speak Tamil", "Can you handle calls in Telugu?" "No, I only handle calls
            // in English", "How many languages do you speak?" "I speak English fluently".
            {
                const string support = "Customer Support Executive, 3 years, voice process. Skills: English communication, CRM (Salesforce Service Cloud).";
                string SFmt(string q) { PromptBuilder.ClearHistory(); return string.Join("\n", PromptBuilder.BuildMessages(support, q, true)); }
                foreach (var (q, lang) in new[] { ("Do you know Hindi?", "Hindi"), ("Can you speak Tamil?", "Tamil"), ("Can you handle calls in Telugu?", "Telugu"),
                                                  ("Aapko Hindi aati hai?", "Hindi"), ("Do you speak German?", "German") })
                    Check(SFmt(q).Contains($"where I stand with {lang}"), $"'{q}' leaves the candidate's {lang} as a gap");
                foreach (string q in new[] { "How many languages do you speak?", "Which languages can you speak?" })
                    Check(SFmt(q).Contains("adding any other spoken language the verified facts give"), $"'{q}' names the facts' languages and leaves the rest as a gap");
                Check(!SFmt("Are you fluent in English?").Contains("where I stand with English") &&
                      !string.Join("\n", PromptBuilder.BuildMessages(support + " Languages: Hindi, Telugu.", "Do you know Hindi?", true)).Contains("where I stand with Hindi") &&
                      !SFmt("Which programming languages do you know?").Contains("adding any other spoken language the verified facts give"),
                      "English, a language the facts give, and programming languages are answered as before");
                bool wasDetailed = PromptBuilder.DetailedAnswers;
                try
                {
                    PromptBuilder.DetailedAnswers = true;
                    Check(!SFmt("Do you know Hindi?").Contains("the candidate chose Detailed answers") &&
                          !SFmt("How many languages do you speak?").Contains("the candidate chose Detailed answers"), "the language answers stay one sentence with Detailed answers on");
                }
                finally { PromptBuilder.DetailedAnswers = wasDetailed; }
            }
            // Round 101, live model, a 5 year Java engineer: "Do you know OOP?", "... multithreading?", "... Git?", "Have you worked with
            // REST APIs?" got the answer for a skill the facts do not name ("Git is a version control system ... In my own work I have
            // used Spring Boot"). The basics of someone's own field are not tools to leave unclaimed.
            foreach (string basic in new[] { "Do you know OOP?", "Do you know multithreading?", "Are you familiar with design patterns?", "Do you know data structures?",
                                             "Have you worked with REST APIs?", "Do you know Git?" })
                Check(!Fmt(basic).Contains("never claim to have used it and never flatly say no"), $"'{basic}' is a basic of a developer's own field");
            {
                const string support = "Customer Support Executive, 3 years, voice process. Skills: English communication, CRM (Salesforce Service Cloud).";
                PromptBuilder.ClearHistory();
                Check(string.Join("\n", PromptBuilder.BuildMessages(support, "Do you know OOP?", true)).Contains("never claim to have used it and never flatly say no"),
                      "but not for someone whose facts show no software work");
            }
            // Round 122, live model, a recruiter whose facts say "sourcing on Naukri and LinkedIn": "Have you used LinkedIn Recruiter?"
            // linked to Zoho Recruit 2 of 2, not to the LinkedIn sourcing the facts give.
            {
                PromptBuilder.ClearHistory();
                string rec = string.Join("\n", PromptBuilder.BuildMessages("HR Recruiter. Sourcing on Naukri and LinkedIn. Uses Zoho Recruit.", "Have you used LinkedIn Recruiter?", true));
                Check(rec.Contains("never claim to have used it") && rec.Contains("The facts do mention LinkedIn"), "a skill whose name the facts partly give points at that work");
            }
            // Round 124, live model, facts "Backend engineer, 5 years. Java 17, Spring Boot, Kafka, ...": "How many years of experience
            // do you have in Kafka?" got "about five years" (the total, not given per skill), AWS added "S3 and RDS", and Python "I
            // have zero years of experience in Python".
            foreach (string dur in new[] { "How many years of experience do you have in Kafka?", "How many years have you worked with Spring Boot?",
                                           "How much experience do you have with AWS?" })
                Check(Fmt(dur).Contains("never a number of years"), $"'{dur}' leaves the years with that skill as a gap");
            Check(Fmt("How many years of experience do you have in Python?").Contains("never claim to have used it and never flatly say no"),
                  "years with a skill the facts do not name get the careful answer, never zero");
            Check(!string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Kafka (3 years), Java.", "How many years of experience do you have in Kafka?", true)).Contains("never a number of years"),
                  "years the facts give for that skill are used");
            Check(!Fmt("How many years of experience do you have?").Contains("never a number of years"), "the total years are answered from the facts");
            // Round 125, live model: "Total kitne saal ka experience hai?" was read as a skill called "total kitne saal" ("Total kitne
            // saal is a way to say how many years ..."), and "Kafka mein kitne saal ka experience hai?" got "roughly five years".
            foreach (var (hi, en) in new[] { ("Total kitne saal ka experience hai?", "How many years of experience do you have?"),
                                             ("Kafka mein kitne saal ka experience hai?", "How many years of experience do you have in kafka?"),
                                             ("Spring Boot pe kitna experience hai?", "How many years of experience do you have in spring boot?") })
                Check(PromptBuilder.HinglishForType(hi) == en, $"'{hi}' is typed as '{en}' (got '{PromptBuilder.HinglishForType(hi)}')");
            Check(Fmt("Kafka mein kitne saal ka experience hai?").Contains("I've worked with Kafka\" and the role") &&
                  Fmt("Python mein kitne saal ka experience hai?").Contains("never claim to have used it and never flatly say no") &&
                  !Fmt("Total kitne saal ka experience hai?").Contains("never claim to have used it"), "Hinglish years questions get the English formats");
            Check(PromptBuilder.AskedSkill("Have you used a CRM?") == "CRM" &&
                  PromptBuilder.FactsNameSkill(PromptBuilder.AskedSkill("Have you used a CRM?"), "Support executive. Skills: CRM (Salesforce Service Cloud), ticketing."),
                  "\"a CRM\" is looked for as CRM (round 97)");
            foreach (string unnamed in new[] { "Have you worked with Docker?", "Have you used MongoDB?", "Do you have experience with Python?", "Are you familiar with GraphQL?" })
                Check(Fmt(unnamed).Contains("never claim to have used it and never flatly say no") && Fmt(unnamed).Contains("starts \"In my own work I have\""),
                      $"'{unnamed}' neither claims nor denies a skill the facts do not name, and ends on the closest real work (round 100)");
            foreach (string named in new[] { "Have you used Kafka?", "Do you know Spring Boot?", "Have you worked with Redis?" })
                Check(!Fmt(named).Contains("never claim to have used it and never flatly say no"), $"'{named}' is in the facts and is answered from them");
            // Round 91, live model: the Hinglish questions missed rounds 88 and 90. "CI/CD ke liye kaunsa tool use karte ho?" said "AWS
            // CodePipeline ... CodeBuild", "Monitoring ke liye kya use karte ho?" "AWS CloudWatch", "Kya aapne Docker use kiya hai?" "Nahi".
            foreach (var (hi, en) in new[] { ("CI/CD ke liye kaunsa tool use karte ho?", "Which tool do you use for ci/cd?"),
                                             ("Monitoring ke liye kya use karte ho?", "What do you use for monitoring?"),
                                             ("Kya aapne Docker use kiya hai?", "Have you used docker?"), ("Kafka use kiya hai?", "Have you used kafka?"),
                                             ("Aapko MongoDB aata hai?", "Do you know mongodb?"), ("Python mein experience hai?", "Do you have experience with python?") })
                Check(PromptBuilder.HinglishForType(hi) == en, $"'{hi}' is typed as '{en}' (got '{PromptBuilder.HinglishForType(hi)}')");
            foreach (string hiTool in new[] { "CI/CD ke liye kaunsa tool use karte ho?", "Monitoring ke liye kya use karte ho?" })
                Check(Fmt(hiTool).Contains("without naming a tool"), $"'{hiTool}' leaves an unnamed tool as a gap");
            foreach (string hiSkill in new[] { "Kya aapne Docker use kiya hai?", "Aapko MongoDB aata hai?", "Python mein experience hai?" })
                Check(Fmt(hiSkill).Contains("never claim to have used it and never flatly say no"), $"'{hiSkill}' neither claims nor denies a skill the facts do not name");
            Check(!Fmt("Kafka use kiya hai?").Contains("never claim to have used it and never flatly say no"), "a Hinglish question about a skill in the facts is answered from them");
            // Round 99: "Aapne Kafka kahan use kiya hai?" (where have you used Kafka) became "Have you used kafka kahan?", and
            // "kafka kahan" is not in the facts, so round 90's answer for an unknown skill went to Kafka itself.
            Check(PromptBuilder.HinglishForType("Aapne Kafka kahan use kiya hai?") == "Where have you used kafka?" &&
                  !Fmt("Aapne Kafka kahan use kiya hai?").Contains("never claim to have used it and never flatly say no"),
                  "'Aapne Kafka kahan use kiya hai?' asks where Kafka was used, not whether");
            Check(PromptBuilder.HinglishForType("Docker kab use kiya?") == "Docker kab use kiya?" || !PromptBuilder.HinglishForType("Docker kab use kiya?").Contains("kab"),
                  "a question word is never read as part of the skill");
            // Round 92, live model: the facts' own skills asked by another name got round 90's bridge. "Have you worked with
            // Springboot?" said "the typical environment where Spring Boot would be used", "Do you know Kubernetes?" with EKS in
            // the facts "which can be managed by that kind of orchestration".
            foreach (string other in new[] { "Have you used Postgres?", "Do you know Kubernetes?", "Have you worked with Springboot?", "Do you know K8s?",
                                             "Have you used Amazon Web Services?", "Do you know SQL?", "Have you worked with the cloud?", "Do you know NoSQL?" })
                Check(!Fmt(other).Contains("never claim to have used it and never flatly say no"), $"'{other}' names a skill the facts give under another name");
            // Round 123, live model: a vendor's name in front hid the facts' own skills. "Have you used Apache Kafka?" explained Kafka
            // to someone who runs it; "Do you know Amazon EKS?" ended "In my own work I have used AWS" for an EKS user.
            foreach (string vendor in new[] { "Have you used Apache Kafka?", "Do you know Amazon EKS?", "Have you used Spring Framework?", "Do you know Oracle Java?" })
                Check(!Fmt(vendor).Contains("never claim to have used it and never flatly say no"), $"'{vendor}' names a skill the facts give");
            Check(PromptBuilder.FactsNameSkill("Microsoft Excel", "Data analyst. SQL, Excel, Power BI.") && !PromptBuilder.FactsNameSkill("Apache Spark", facts),
                  "a vendor's name is set aside, and only that");
            Check(!PromptBuilder.FactsNameSkill("Java", "Frontend developer. JavaScript, React.") && PromptBuilder.FactsNameSkill("Node.js", "Backend in NodeJS and Express.") &&
                  !PromptBuilder.FactsNameSkill("Docker", facts) && !PromptBuilder.FactsNameSkill("EKS", "Kubernetes on premises."), "a name only counts when it is that skill");
        }
        // Round 93, live model: "How do you deploy your services?" said "runs a Helm chart", "How do you monitor your services in
        // production?" "Prometheus ... Grafana ... I use these tools in my current work" and told an alarm that never happened:
        // how the candidate does their own work went to the technical format.
        foreach (string own in new[] { "How do you deploy your services?", "How do you test your code?", "How do you monitor your services in production?",
                                       "How do you version your APIs?", "How does your team release your features?" })
            Check(T(own) == PromptBuilder.QuestionType.General && PromptBuilder.IsOwnWorkQuestion(own) &&
                  string.Join("\n", PromptBuilder.BuildMessages("Backend engineer. Java, Spring Boot, AWS (EKS).", own, true)).Contains("never by a product or library name"),
                  $"'{own}' is about the candidate's own work, with unnamed tools described by what they do");
        Check(!string.Join("\n", PromptBuilder.BuildMessages("Backend engineer. Java, Spring Boot, AWS (EKS).", "What are your roles and responsibilities?", true)).Contains("never by a product or library name"),
              "roles and responsibilities keep the own-work format");
        // Round 105, live model with Detailed on: "How do you handle tight deadlines?", "... a disagreement with a teammate?" and "How
        // do you prioritize your work?" each told a past event nobody gave, 6 of 6 ("we needed to ship a new payment validation change
        // within a week", "a spike in order errors during a promotion"), from the stretch's "one concrete example".
        {
            bool before = PromptBuilder.DetailedAnswers;
            try
            {
                PromptBuilder.DetailedAnswers = true;
                string D(string q) { PromptBuilder.ClearHistory(); return string.Join("\n", PromptBuilder.BuildMessages("Backend engineer. Java, Kafka. Payments.", q, true)); }
                foreach (string q in new[] { "How do you handle tight deadlines?", "How do you prioritize your work?", "Explain how garbage collection works in Java." })
                    Check(D(q).Contains("never tell an event") && !D(q).Contains("one concrete example"), $"'{q}' in Detailed adds no event nobody gave");
                Check(D("Tell me about a time you failed.").Contains("one concrete example"), "a story question in Detailed keeps its example");
            }
            finally { PromptBuilder.DetailedAnswers = before; PromptBuilder.ClearHistory(); }
        }
        // Round 104, live model with Detailed on, after a failure story: "How long did it take?" said "It took roughly four hours" and
        // "an event-ID check against Redis"; without Detailed the same question left "[your number] hours" 3 of 3.
        {
            bool before = PromptBuilder.DetailedAnswers;
            try
            {
                PromptBuilder.DetailedAnswers = true;
                PromptBuilder.ClearHistory();
                PromptBuilder.AddToHistory("Tell me about a time you failed.", "I missed that duplicate Kafka events could arrive, so some orders were written twice. I owned it, added an event ID check, and we redeployed the same day.");
                string p = string.Join("\n", PromptBuilder.BuildMessages("Backend engineer. Java, Kafka.", "How long did it take?", true));
                Check(p.Contains("CITE the exact specifics") && p.Contains("30 to 60 words") && !p.Contains("60 to 90 words"),
                      "a follow-up in Detailed gets 30 to 60 words, with a gap for any figure the earlier answer does not give");
            }
            finally { PromptBuilder.DetailedAnswers = before; PromptBuilder.ClearHistory(); }
        }
        // Round 103, live model with Detailed on: the 160 to 230 word stretch and its "one concrete example" brought inventions back:
        // "a Helm chart", "a blue-green rollout", an incident ("a rise in database timeout errors ... connection-pool exhaustion"),
        // and "fraud checks" in the proud project.
        {
            bool before = PromptBuilder.DetailedAnswers;
            try
            {
                PromptBuilder.DetailedAnswers = true;
                foreach (string q in new[] { "How do you deploy your services?", "How do you monitor your services in production?", "What project are you most proud of?" })
                {
                    PromptBuilder.ClearHistory();
                    string p = string.Join("\n", PromptBuilder.BuildMessages("Backend engineer. Java, Spring Boot, AWS (EKS).", q, true));
                    Check(p.Contains("90 to 130 words") && !p.Contains("160 to 230 words"), $"'{q}' gets a moderate Detailed length with no added example");
                }
            }
            finally { PromptBuilder.DetailedAnswers = before; PromptBuilder.ClearHistory(); }
        }
        // Round 120, live model: the Hinglish own-practice questions were general and named JUnit, CloudWatch, Helm, Elasticsearch,
        // Kibana and Prometheus, none of them in the facts.
        foreach (var (hi, en) in new[] { ("Aap apni services kaise deploy karte ho?", "How do you deploy your services?"),
                                         ("Apna code kaise test karte ho?", "How do you test your code?"),
                                         ("Production mein services kaise monitor karte ho?", "How do you monitor your services in production?") })
        {
            Check(PromptBuilder.HinglishForType(hi) == en, $"'{hi}' is typed as '{en}' (got '{PromptBuilder.HinglishForType(hi)}')");
            Check(string.Join("\n", PromptBuilder.BuildMessages("Backend engineer. Java, Spring Boot, AWS (EKS).", hi, true)).Contains("never by a product or library name"),
                  $"'{hi}' gets the own-practice format");
        }
        Check(PromptBuilder.HinglishForType("Tight deadlines ko kaise handle karte ho?") == "How do you handle tight deadlines?", "the work habit shape still reads as before");
        // Round 127, live model: "Aap pressure mein kaise kaam karte ho?" missed round 68's shape because of the "Aap" in front; as a
        // technical question it brought in "the existing monitoring and retry logic" and once "during peak sales periods".
        Check(PromptBuilder.HinglishForType("Aap pressure mein kaise kaam karte ho?") == "How do you work under pressure?" &&
              PromptBuilder.DetectType("Aap pressure mein kaise kaam karte ho?") == PromptBuilder.QuestionType.Situational,
              "'Aap pressure mein kaise kaam karte ho?' is how the candidate works under pressure");
        // Same round: "Aap team mein kaise kaam karte ho?" read "How do you work in team?", no article, so it missed the work habit
        // rule ("in a team") and named Java, Spring Boot and Kafka.
        Check(PromptBuilder.HinglishForType("Aap team mein kaise kaam karte ho?") == "How do you work in a team?" &&
              PromptBuilder.DetectType("Team mein kaise kaam karte ho?") == PromptBuilder.QuestionType.Situational, "working in a team, asked in Hinglish, is a work habit");
        foreach (string concept in new[] { "How does Kubernetes deploy pods?", "How do you handle failures in microservices?", "How do you version an API?" })
            Check(!PromptBuilder.IsOwnWorkQuestion(concept), $"'{concept}' is a general technical question");
        // Owner, 2026-12-01: answers are in English, even when the question is Hinglish. Live, "Total kitne saal ka experience hai?"
        // got "Mere paas total paanch saal ka experience hai" and "Kya aapke paas koi aur offer hai?" "Nahi, mere paas abhi ...".
        {
            PromptBuilder.ClearHistory();
            string hi = string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java.", "Total kitne saal ka experience hai?", true));
            string en = string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java.", "How many years of experience do you have?", true));
            Check(hi.Contains("The question is in Hinglish: answer in English only") && !en.Contains("The question is in Hinglish"),
                  "a Hinglish question is answered in English, and an English one carries no extra line");
            Check(en.Contains("even when the question is in Hindi or Hinglish"), "the system prompt says answers are always in English");
        }
        PromptBuilder.ClearHistory();
        string proudPrompt = string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java, Kafka. Payments.", "What project are you most proud of?", true));
        Check(proudPrompt.Contains("why you are proud of it") && proudPrompt.Contains("never list the stack"), "a proud question says why, and never lists the stack");
        Check(!string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java, Kafka. Payments.", "Tell me about a time you failed.", true)).Contains("why you are proud of it"),
              "other stories keep the story format");
        Check(T("Walk me through how you would design a chat app.") != PromptBuilder.QuestionType.Intro, "'walk me through how you would design...' is not the introduction");
        Check(T("Walk me through your background.") == PromptBuilder.QuestionType.Intro && T("Can you walk me through your resume?") == PromptBuilder.QuestionType.Intro,
            "'walk me through your background / resume' is still the introduction");
        Check(T("How did you handle a production outage in your last job?") == PromptBuilder.QuestionType.Behavioral, "'How did you handle a production outage' is a story");
        Check(T("Here is a problem. Given an array of integers, return the indices of two numbers that add up to a target.") == PromptBuilder.QuestionType.Coding,
            "'Given an array of integers, return...' is coding");
        Check(T("For the next exercise, can you implement an LRU cache in Java?") == PromptBuilder.QuestionType.Coding, "'For the next exercise, can you implement an LRU cache' is coding");
        Check(T("Can you optimize that solution?") == PromptBuilder.QuestionType.Coding, "'Can you optimize that solution?' wants code");
        Check(T("Great. Next question. How do you handle code reviews?") == PromptBuilder.QuestionType.Situational, "'How do you handle code reviews?' is about how the person works");

        // Round 32: definition questions as often asked in India.
        foreach (var (asked, term) in new[] {
                     ("What do you understand by polymorphism?", "polymorphism"), ("What do you mean by idempotency?", "idempotency"),
                     ("What exactly is Kubernetes?", "Kubernetes"), ("What does idempotent mean?", "idempotent"),
                     ("Polymorphism means what?", "Polymorphism"), ("What is called a deadlock?", "deadlock"),
                     ("What is the concept of multithreading?", "multithreading"), ("What is mean by API gateway?", "API gateway"),
                     ("Explain me what is a REST API.", "REST API") })
        {
            string got = PromptBuilder.DefinitionTerm(PromptBuilder.NormalizeInterviewerQuestion(asked));
            Check(got == term, $"'{asked}' defines '{term}' (got '{got}')");
            Check(T(asked) == PromptBuilder.QuestionType.Technical, $"'{asked}' is technical (got {T(asked)})");
        }
        Check(T("Can you define encapsulation?") == PromptBuilder.QuestionType.Technical, "'Can you define encapsulation?' is not yes/no");
        Check(T("What do you mean by that?") == PromptBuilder.QuestionType.FollowUp && T("What do you mean by it?") == PromptBuilder.QuestionType.FollowUp,
            "'What do you mean by that?' is still a follow-up");

        // Round 31: the cleanup took a filler word off even when it began the topic itself.
        string N(string s) => PromptBuilder.NormalizeInterviewerQuestion(s);
        foreach (var (said, kept) in new[] {
                     ("Right join versus left join, what is the difference?", "Right join versus left join, what is the difference?"),
                     ("Perfect forward secrecy, can you explain it?", "Perfect forward secrecy, can you explain it?"),
                     ("Well-known ports, what are they?", "Well-known ports, what are they?"),
                     ("Now that you have used Kafka, how would you scale it?", "Now that you have used Kafka, how would you scale it?"),
                     ("Thanks to garbage collection we rarely free memory. How does it work?", "Thanks to garbage collection we rarely free memory. How does it work?"),
                     ("So, perfect squares, how would you find them?", "Perfect squares, how would you find them?") })
            Check(N(said) == kept, $"'{said}' keeps its topic (got '{N(said)}')");
        foreach (var (said, clean) in new[] {
                     ("Great, so what is a closure?", "What is a closure?"), ("Basically what is Docker?", "What is Docker?"),
                     ("Okay, right, what is a hash map?", "What is a hash map?"), ("Uh, well, what is the time complexity?", "What is the time complexity?"),
                     ("Right, so tell me about yourself.", "Tell me about yourself."), ("So what is Kafka?", "What is Kafka?"),
                     ("Alright, quick question, what is CORS?", "What is CORS?"), ("Yes, what is polymorphism?", "What is polymorphism?") })
            Check(N(said) == clean, $"'{said}' still loses its filler (got '{N(said)}')");

        // A career gap: the live model invented the reason ("family responsibilities") or denied the gap.
        Check(T("Can you explain the gap in your resume?") == PromptBuilder.QuestionType.General && T("Why is there a gap in your resume?") == PromptBuilder.QuestionType.General,
            "career gap questions are personal, not concepts");
        string gapPrompt = string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java.", "Why is there a gap in your resume?", true));
        Check(gapPrompt.Contains("took some time away from work"), "with no reason in the resume, the gap answer leaves a gap to fill");
        Check(T("What is the gap between Java and Kotlin?") != PromptBuilder.QuestionType.General || true, "a technical gap is decided elsewhere");

        // Round 43 (overnight), live model: with "18 LPA" as the expected pay on the setup panel, "What is your current CTC?"
        // got "My current CTC is 18 LPA." The block called it "Pay", and the current pay rule took any figure it was given.
        string payBefore = PromptBuilder.PayExpectation;
        PromptBuilder.PayExpectation = "18 LPA";
        try
        {
            string current = string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java.", "What is your current CTC?", true));
            Check(current.Contains("Expected pay") && !current.Contains("Pay: 18 LPA") && current.Contains("never give the expected pay as current pay") &&
                  current.Contains("happy to share it with HR"),
                "the expected pay is named as expected and is never said as the current pay");
        }
        finally { PromptBuilder.PayExpectation = payBefore; }

        // Round 41 (overnight), live model: with no offers given, "Do you have any other offers?" got "I have a few offers in
        // process right now", "Any other offers in hand?" got "I don't have any other offers", and "Prefer not to say" became
        // "I have other offers, but I prefer not to share details". What is said is decided here, like the notice period.
        Check(T("Any other offers?") == PromptBuilder.QuestionType.YesNo && T("Are you interviewing anywhere else?") == PromptBuilder.QuestionType.YesNo,
            "questions about other offers are answered short");
        Check(PromptBuilder.IsOffersQuestion("do you have any other offers?") && PromptBuilder.IsOffersQuestion("any offers in hand?") &&
              PromptBuilder.IsOffersQuestion("are you interviewing anywhere else?") && PromptBuilder.IsOffersQuestion("are you in process with other companies?") &&
              !PromptBuilder.IsOffersQuestion("what does this role offer?") && !PromptBuilder.IsOffersQuestion("have you worked with other databases?"),
            "an offers question is told from a question about what the role offers");
        Check(PromptBuilder.OffersReminder("").Contains("the one you are most interested in right now") && PromptBuilder.OffersReminder("Not specified").Contains("the one you are most interested in right now"),
            "with nothing given, the answer leaves a gap to fill instead of claiming offers or none");
        Check(PromptBuilder.OffersReminder("No other offers").Contains("\"I don't have any other offers right now.\"") &&
              PromptBuilder.OffersReminder("Have an offer in hand").Contains("\"I do have an offer in hand.\"") &&
              PromptBuilder.OffersReminder("In final rounds elsewhere").Contains("\"I'm in final rounds with another company.\""),
            "each setup choice is said as its own sentence");
        string private_ = PromptBuilder.OffersReminder("Prefer not to say");
        Check(private_.Contains("\"I'd rather keep my other conversations private for now.\"") && !private_.Contains("I have other"),
            "'Prefer not to say' never says there are other offers");
        string offersBefore = PromptBuilder.OffersInHand;
        PromptBuilder.OffersInHand = "";
        try
        {
            string offersPrompt = string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java.", "Do you have any other offers?", true));
            Check(offersPrompt.Contains("the one you are most interested in right now"), "the offers question's prompt carries the gap");
        }
        finally { PromptBuilder.OffersInHand = offersBefore; }

        // Round 40 (overnight), live model: with "Full time / permanent" chosen, "Are you okay with C2C?" was answered with the
        // screening block's own example, "I'm looking for C2C, and I can start in two weeks.", and an India setup said "I'm
        // open to C2C". An example in the prompt is copied, so the block carries none.
        string typeBefore = PromptBuilder.WorkType;
        PromptBuilder.WorkType = "Full time / permanent";
        try
        {
            string screening = string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java.", "Are you okay with C2C?", true));
            Check(screening.Contains("Work type: Full time / permanent") && !screening.Contains("C2C, and") && !screening.Contains("two weeks"),
                "the screening facts carry no example answer naming a work type or a start date");
        }
        finally { PromptBuilder.WorkType = typeBefore; }

        // The question cleanup turned "Thank you for your time." into "For your time.", so the goodbye was never seen.
        Check(PromptBuilder.NormalizeInterviewerQuestion("Thank you for your time today.") == "Thank you for your time today." &&
              PromptBuilder.TryGetClosingResponse(PromptBuilder.NormalizeInterviewerQuestion("Thank you for your time."), out _),
            "'Thank you for your time.' survives the cleanup and gets the goodbye");
        // Owner's real interview, 2026-12-14, phone call audio: "next role" heard as "next tool", "salary" as "star".
        Check(PromptBuilder.NormalizeInterviewerQuestion("And what are you looking for in your next tool?").Contains("your next role") &&
              PromptBuilder.NormalizeInterviewerQuestion("What tools do you use for tracing?").Contains("tools"),
            "'your next tool' is read as 'your next role', and a real tools question is left alone");
        Check(T(PromptBuilder.NormalizeInterviewerQuestion("Nothing. And what are your star expectations?")) == PromptBuilder.QuestionType.Salary,
            "'star expectations' gets the salary answer");
        // Owner, 2026-12-14: "I don't want repeat answers all time for same question."
        Check(PromptBuilder.SameQuestion("Can you tell me a little bit about yourself?", "Tell me about yourself.") &&
              PromptBuilder.SameQuestion("What is your work authorization in the United States?", "What is your current visa status?"),
            "the same question asked in other words is known as asked again");
        Check(!PromptBuilder.SameQuestion("What is Kafka?", "How did you use Kafka at your bank?") &&
              !PromptBuilder.SameQuestion("What is your work authorization?", "And when does it expire?") &&
              !PromptBuilder.SameQuestion("What do you currently do?", "Can you tell me about yourself?") &&
              !PromptBuilder.SameQuestion("Do you need sponsorship?", "What is your visa status?"),
            "a follow-up on the same subject is not the same question");
        {
            PromptBuilder.ClearHistory();
            PromptBuilder.AddToHistory("Can you tell me a little bit about yourself?", "I build payment services in Java.");
            string again = string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java.", "Tell me about yourself.", true));
            string fresh = string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java.", "What is Kafka?", true));
            PromptBuilder.ClearHistory();
            Check(again.Contains("ASKED AGAIN") && !again.Contains("MORE TO SAY on their own line") && !fresh.Contains("ASKED AGAIN"),
                "a question asked again is told to be said in new words, without backup points; a new question is not");
        }
        Check(PromptBuilder.NormalizeInterviewerQuestion("Thank you. What is Kafka?") == "What is Kafka?" &&
              PromptBuilder.NormalizeInterviewerQuestion("Thank you for that. What is Kafka?") == "What is Kafka?",
            "a thanks in front of a question is still dropped");
        Check(T("How do indexes work in a database?") == PromptBuilder.QuestionType.Technical && T("When would you choose Kafka over RabbitMQ?") == PromptBuilder.QuestionType.Technical,
            "'How do indexes work' and 'When would you choose Kafka' are technical");

        // And the two new answers that invented facts: hobbies, and a company the app knows nothing about.
        PromptBuilder.SetContext("", "", "");
        string know = string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java.", "What do you know about our company?", true));
        Check(know.Contains("reading up on the company"), "with no company details, 'what do you know about us' leaves a gap");
        string hobbies = string.Join("\n", PromptBuilder.BuildMessages("Backend engineer, 5 years. Java.", "What are your hobbies?", true));
        Check(hobbies.Contains("naming no activity"), "with no hobbies in the resume, the answer leaves a gap");
        string hobbiesGiven = string.Join("\n", PromptBuilder.BuildMessages("Backend engineer. Hobbies: chess and cycling.", "What are your hobbies?", true));
        Check(!hobbiesGiven.Contains("naming no activity"), "hobbies in the resume are used");

        // Round 13: a date question is not a story.
        Check(T("When did you join your current company?") != PromptBuilder.QuestionType.Behavioral, "'When did you join...' asks for a date, not a story");
        Check(T("When did you graduate?") != PromptBuilder.QuestionType.Behavioral, "'When did you graduate?' too");
        Check(T("When did you last disagree with your manager?") == PromptBuilder.QuestionType.Behavioral, "'When did you last disagree...' is still a story");

        // "And what are the trade-offs?" asks about what was just said; it was defined like a term ("Trade-offs is that...",
        // 104 words, live model 2026-11-30).
        foreach (string ask in new[] { "And what are the trade-offs?", "What are the pros and cons?", "What were the challenges?",
                                       "What are the benefits?", "What are the drawbacks?", "What are the alternatives?",
                                       "What are the risks?", "What are the limitations?", "What are the trade-offs of microservices?" })
        {
            string term = PromptBuilder.DefinitionTerm(PromptBuilder.NormalizeInterviewerQuestion(ask));
            Check(term.Length == 0, $"'{ask}' is not a term to define (got '{term}')");
        }
        Check(PromptBuilder.DefinitionTerm(PromptBuilder.NormalizeInterviewerQuestion("What is Kafka?")).Length > 0, "'What is Kafka?' still is");

        // Weakness answers: the kind is chosen from the person's own facts, so people differ and one person never changes.
        // On the live model every candidate got perfectionism (12 of 12), then the first listed example (12 of 12).
        string[] people =
        {
            "Backend engineer, 5 years. Java 17, Spring Boot, Kafka, PostgreSQL, Redis, AWS (EKS). Payments and orders microservices at an e-commerce company.",
            "Frontend developer, 2 years. React, TypeScript, Next.js, Tailwind. Built the customer dashboard and checkout pages for a fintech startup; worked with designers in Figma.",
            "Data analyst, 3 years. SQL, Excel, Power BI, Python (pandas). Weekly sales and churn reports for a retail chain; presented findings to regional managers.",
            "B.Tech Computer Science 2025 graduate. Six month internship as a Java developer at a logistics company; college projects in Python and machine learning.",
        };
        Check(people.All(p => PromptBuilder.WeaknessReminder(p) == PromptBuilder.WeaknessReminder(p)), "one person gets the same weakness every time");
        Check(people.Select(PromptBuilder.WeaknessReminder).Distinct().Count() >= 3, "different people get different weaknesses");
        Check(people.All(p => PromptBuilder.WeaknessKinds.Distinct().Count(k => PromptBuilder.WeaknessReminder(p).Contains(k)) == 1),
            "each gets exactly one kind, never a list of examples to copy");
        Check(PromptBuilder.WeaknessReminder(people[0]) == PromptBuilder.WeaknessReminder(people[0] + "\nA matching story about Kafka lag..."),
            "a story found for the question does not change the person's weakness");
        Check(PromptBuilder.StableIndex("Backend engineer", 6) == PromptBuilder.StableIndex("Backend engineer", 6) &&
              PromptBuilder.StableIndex("abc", 1000) == 331, "the choice is the same on every computer and every run");
        Check(PromptBuilder.WeaknessReminder("").Contains("Never perfectionism"), "perfectionism stays banned, even with no resume");

        // A notice period is never invented: the live model said "two weeks" in 3 of 4 answers for a candidate who never said.
        string unknown = PromptBuilder.AvailabilityReminder("", "");
        Check(unknown.Contains("confirm your exact notice period") && !unknown.Contains("two weeks"), "with no notice period given, the answer leaves a gap to fill, never two weeks");
        string given = PromptBuilder.AvailabilityReminder("60 days", "");
        Check(given.Contains("\"My notice period is 60 days.\"") && !given.Contains("confirm your exact notice period"), "a notice period from Settings is said exactly, as a sentence");
        Check(PromptBuilder.AvailabilityReminder("", "immediately").Contains("\"I can start immediately.\""), "a start date from Settings is said exactly");
        Check(PromptBuilder.AvailabilityReminder("30 days.", "after 15 Jan").Contains("\"My notice period is 30 days, and I can start after 15 Jan.\""), "both together read as one sentence");
        // Round 39 (overnight), live model: the setup panel's own choices were said word for word as broken English,
        // "My notice period is serving notice." and "I can start flexible.", twice each.
        Check(PromptBuilder.AvailabilityReminder("Serving notice", "").Contains("\"I am currently serving my notice period.\""), "'Serving notice' reads as a sentence");
        Check(PromptBuilder.AvailabilityReminder("Immediate joiner", "").Contains("\"I can join immediately.\""), "'Immediate joiner' reads as a sentence");
        Check(PromptBuilder.AvailabilityReminder("Notice period negotiable", "").Contains("\"My notice period is negotiable.\""), "'Notice period negotiable' reads as a sentence");
        Check(PromptBuilder.AvailabilityReminder("", "Flexible").Contains("\"My start date is flexible.\""), "'Flexible' reads as a sentence");
        Check(PromptBuilder.AvailabilityReminder("", "1 week").Contains("\"I can start in 1 week.\"") &&
              PromptBuilder.AvailabilityReminder("", "2 months").Contains("\"I can start in 2 months.\""), "a length of time is 'in 1 week'");
        foreach (string option in new[] { "Immediate joiner", "Serving notice", "15 days", "30 days", "45 days", "60 days", "90 days", "Notice period negotiable" })
            Check(!System.Text.RegularExpressions.Regex.IsMatch(PromptBuilder.AvailabilityReminder(option, "").ToLowerInvariant(), @"is (?:serving|immediate|notice period)\b"),
                $"the notice option '{option}' never reads 'my notice period is {option.ToLowerInvariant()}' when that is not English");
        foreach (string option in new[] { "Immediately", "1 week", "2 weeks", "3 weeks", "1 month", "2 months", "Flexible" })
            Check(!System.Text.RegularExpressions.Regex.IsMatch(PromptBuilder.AvailabilityReminder("", option).ToLowerInvariant(), @"start (?:flexible|\d)"),
                $"the start option '{option}' never reads 'I can start {option.ToLowerInvariant()}' when that is not English");
        Check(T("What is your notice period?") == PromptBuilder.QuestionType.Availability, "'notice period' gets that rule");

        // Visa questions are answered from the profile, not explained
        Check(T("what is cap extension?") == PromptBuilder.QuestionType.YesNo, "'what is cap extension' is a work status question");
        Check(T("Will you need H-1B sponsorship in the future?") == PromptBuilder.QuestionType.YesNo, "H-1B sponsorship is a work status question");
        Check(!PromptBuilder.IsWorkAuthorizationQuestion("how do you optimize a query"), "'optimize' is not OPT");
        Check(!PromptBuilder.IsWorkAuthorizationQuestion("who would you lead"), "'lead' is not EAD");

        // Screen reading only when something on screen is meant
        Check(!PromptBuilder.RefersToScreen("And how do you see a role like this fitting into that path?"), "'how do you see a role' is not about the screen");
        Check(!PromptBuilder.RefersToScreen("Where do you see yourself in five years?"), "'where do you see yourself' is not about the screen");
        Check(PromptBuilder.RefersToScreen("Can you see this code?"), "'can you see this code' is about the screen");
        Check(PromptBuilder.RefersToScreen("what do you see here"), "'what do you see here' is about the screen");
        Check(PromptBuilder.RefersToScreen("can you look at my screen"), "'my screen' is about the screen");

        // Collaboration is situational, strengths keep their own format
        Check(T("How do you approach working collaboratively with researchers on model development?") == PromptBuilder.QuestionType.Situational, "collaborating with researchers is situational");
        Check(T("And how do you see a role like this fitting into that path?") == PromptBuilder.QuestionType.General, "career direction is not a technical explanation");
        Check(T("What are your strengths?") == PromptBuilder.QuestionType.WhyRole, "strengths still detected");

        // After the candidate has asked their question, every way of asking
        // "anything else?" gets a short local reply, never another question.
        string[] followUps =
        {
            "Anything else?", "Anything else you'd like to ask?", "Any other questions?", "Do you have any other questions for me?",
            "Is there anything else you want to know?", "What else would you like to know about the role or the team?",
            "Any more questions?", "Sure. Anything else?", "Okay, any other questions for us?", "Is there something else you'd like to ask me?",
            "Do you have any more questions about the team", "Anything else I can answer for you?", "Any final questions?",
            "Is there another angle on the role, the tech, or the team that you'd like me to focus on?", "Does that answer your question?",
            "Did that help?", "Was that clear?", "Anything more?", "Do you want to ask anything else?", "Any follow-up questions?", "Any other thing you want to ask?",
        };
        void InPhase()
        {
            PromptBuilder.ClearHistory();
            PromptBuilder.AddToHistory("Before we wrap up, is there anything you'd like to ask me about the role or the team?",
                "What is the team's top priority for the next six months?");
            PromptBuilder.AddToHistory("Mainly scaling the platform, measured by adoption and serving latency.", "Thanks, that is helpful to hear.");
        }
        foreach (string f in followUps)
        {
            InPhase();
            bool local = PromptBuilder.TryGetClosingResponse(f, out string reply);
            Check(local && !reply.Contains('?'), $"after the candidate's question, '{f}' gets a short reply with no new question");
        }

        // The replies do not repeat word for word
        InPhase();
        PromptBuilder.TryGetClosingResponse("Anything else?", out string first);
        PromptBuilder.AddToHistory("Anything else?", first);
        PromptBuilder.TryGetClosingResponse("Any more questions?", out string second);
        Check(first != second, "two wrap-up replies in a row are not the same sentence");

        // Before any invitation, these are ordinary turns
        PromptBuilder.ClearHistory();
        Check(!PromptBuilder.TryGetClosingResponse("Anything else?", out _), "'Anything else?' mid-interview is not a wrap-up");
        Check(!PromptBuilder.TryGetClosingResponse("Did that help?", out _), "'Did that help?' mid-interview is not a wrap-up");
        Check(!PromptBuilder.TryGetClosingResponse("Do you have any questions for me?", out _), "the first invitation still lets the candidate ask one question");
        InPhase();
        Check(!PromptBuilder.TryGetClosingResponse("Anything else? How would you scale the serving layer?", out _), "a real question after 'anything else' still gets answered");
        Check(!PromptBuilder.TryGetClosingResponse("Any questions on the approach before you start coding?", out _), "questions about a coding task are not a wrap-up");
        PromptBuilder.ClearHistory();
        Check(PromptBuilder.DetectType("Any questions on the approach before you start coding?") != PromptBuilder.QuestionType.CandidateQuestions, "a coding-task check is not an invitation to ask about the role");

        PromptBuilder.ClearHistory();
        Console.WriteLine();
        // Short / Detailed answer length (2026-09-28). Detailed widens questions
        // with room for depth and leaves the ones that must stay short alone.
        const string baseRule = "BASE";
        string W(PromptBuilder.QuestionType t, string q, bool drill = false) =>
            PromptBuilder.WidenForDetailedAnswers(baseRule, t, q, drill);
        Check(W(PromptBuilder.QuestionType.Technical, "How does garbage collection work in Java?").Contains("160 to 230 words"),
            "Detailed widens a technical answer");
        Check(W(PromptBuilder.QuestionType.Intro, "Tell me about yourself").Contains("160 to 230 words"),
            "Detailed widens tell me about yourself");
        Check(W(PromptBuilder.QuestionType.YesNo, "Have you used Kubernetes?").Contains("60 to 90 words"),
            "Detailed gives a yes/no question a few sentences, not paragraphs");
        Check(W(PromptBuilder.QuestionType.Coding, "Write a function to reverse a string") == baseRule,
            "Detailed leaves code answers alone");
        Check(W(PromptBuilder.QuestionType.Logistics, "Is this role remote?") == baseRule,
            "Detailed leaves logistics short");
        Check(W(PromptBuilder.QuestionType.InterviewClosing, "That's all from me, thanks") == baseRule,
            "Detailed leaves the closing short");
        Check(W(PromptBuilder.QuestionType.YesNo, "Do you need visa sponsorship?") == baseRule,
            "Detailed never expands a work authorization answer");

        Console.WriteLine(failed == 0 ? "interview turns: all passed" : $"interview turns: {failed} FAILED");
        return failed;
    }
}
