## Stray words on a silent screen are no longer shown (2026-12-14, Windows + phone)

Owner, sitting silent with listening on: random words like "Two" appeared. The nova-3 path showed every word the service
returned (the room speech filter only ran on the Flux path, and never on one word). Engine: a result of one or two words
with average confidence under 0.5, heard on the microphone alone (_turn_source says candidate), with nothing else in the
turn yet, is dropped (">>> DROPPED unclear words alone on the microphone (confidence 0.31, 1 words)"); its partial is
never shown. The computer's sound (interviewer) is never dropped. REPLYSIS_LONE_WORD_CONF=0 turns it off. Measured on
nova-3 with the engine's URL: real short answers near and far over room noise scored "Yes" 0.92 to 1.00, "Two" 0.69 to
0.95, "Sure" 0.99, "No" 0.96 to 1.00; the real engine run on near and far phrases dropped none of them. Phone:
src/core/lonewords.ts, same rule in nova.ts (all audio is the phone's mic there).
Mac: apply the same rule where the Mac engine handles nova-3 results.

## Taps near the mic no longer restart speech, and never as a question starts (2026-12-14, Windows)

1.0.58 test: after an answer, 15 s passed with no words while the laptop mic heard taps (loud single 100 ms pieces,
room level about 600). SustainedAudioEvidence counted them as speech, the "hearing but not transcribing" rule decided
speech had stopped, and restarted the engine 75 ms after the next question started: "What is polymorphism?" arrived as
"morphism?" and was never answered. The same restart cut the same question in the 1.0.57 test. Two changes:
SustainedAudioEvidence counts a loud piece only when the previous mic signal line came within 200 ms (a voice runs on,
a tap does not); the exact 1.0.58 tap sequence no longer triggers, a voice with gaps between words still does. And
SpeechHealth.HoldRestartForNewSound: when the computer's sound started within the last 2 s, the restart waits one more
check (5 s), at most once per 20 s, so a working engine shows the question's words first and a dead one is still
restarted. NativeAudioFeed.LastSoundUtc gives the time the computer's sound was last above 1000 (16 bit).
Mac: if the Mac app has a deafness restart, apply both rules there.

## The same question asked again gets a short answer in new words (2026-12-14, Windows + phone)

Owner: "I don't want repeat answers all time for same question." Live model, the same question a second time with the
first answer above: "Tell me about yourself" came back with the same first sentence and the same points in the same
order; the history rule ("never repeat it") and a note beside it did not stop it, because the model follows the FORMAT
line. Now PromptBuilder.SameQuestion compares topic words (framing words dropped; "work authorization", "visa status"
and "work status" are one topic, "about yourself" and "introduce yourself" another), and a question already answered in
the last four turns gets its own FORMAT line: AskedAgainFormat (1 or 2 sentences, a natural lead-in such as "Sure, in
short," then the same facts in new words, never a sentence or five-word run from before, no MORE TO SAY) for long answer
types, or AskedAgainFactFormat ("Like I mentioned," then the same fact) in front of the usual rules for short fact
answers. Live model, 10 of 10: "Like I mentioned, I'm on an H1B." and "Sure, in short, ..." in new words, 32 to 55 words
instead of the same 68. Phone prompt.ts the same; parity 97 turns identical (a repeat session added).
Mac: port SameQuestion, IsAskedAgain and the two format lines into the prompt builder.

## Speech back on nova-3, and two people on one mic told apart by voice (2026-12-14, Windows)

Owner's choice after the lost interview, where the recruiter's call was on a phone on speaker beside the laptop, so both
voices reached the app on the mic. Only nova-3 labels voices (Flux cannot), so the app no longer sets
REPLYSIS_DEEPGRAM_MODEL=flux, and the engine's nova-3 URL adds diarize=true. Measured on one-mic phone-speaker
recordings streamed in real time: 1.7% word errors, the end of a turn known 0.67 s after the voice stopped (0.68 s
without voice labels, so no cost), and every turn of three words or more given the right voice once both had spoken.
Engine: each mic turn's SOURCE line now carries the voice that said most of its final words and how many words had a
label: ">>> SOURCE candidate voice=1 words=9"; a new connection prints ">>> VOICES NEW" (numbers restart). Labels on
words still being spoken lag one speaker behind and are not used. App (VoiceSplit.cs): the voice whose real question
was answered is the interviewer; the voice that reads the answer aloud is the candidate (certain); a voice not yet
placed is the other person; once both are known a third number is nobody; turns under three words count for nothing.
With the split on and learned, the candidate's voice is never answered or shown, and new mic words are shown only once
the turn ends as the interviewer's. Off (exactly as before) with one voice (practising alone), when the voice that asked
also read the answer aloud, when the interviewer was heard on the computer in the last ten minutes (ordinary calls),
and with Flux. Replay tests use the real engine output of three recorded runs (VoiceSplitTests).
Mac: on nova-3 add diarize=true and the same SOURCE suffix; port VoiceSplit and its three hooks (turn end, read-back,
answered) plus the display hold. Readers of SOURCE must take the first word only.

## Answers no longer repeat; the candidate's own words never cover the question (2026-12-14, Windows + phone prompt)

From the owner's real interview log. 1) The per-question CHECK BEFORE ANSWERING block said "Already answered this topic?
-> reuse that answer consistently", and "What do you currently do?" after the intro came back as the intro again (98
words, same points, same order). Now: "Overlaps an earlier answer? keep the facts consistent but never repeat it: no
sentence and no run of points from it again. Answer only what this question adds, in fresh words, in 2 or 3
sentences." Live model: 98 words repeated before, 66 words in fresh words after. Phone prompt.ts the same, parity 91/91.
2) Display only: while an interviewer is in the call, the candidate's own words no longer replace the interviewer's
question in the conversation panel (AutoTurnRules.ShownTranscript; the typer types toward _displayTarget, Auto still
decides from _transcriptTarget). Mac: port 1 into the prompt; for 2, keep the question on screen while the mic speaks.
Also found: in that interview the interviewer was a phone call on speaker, so her voice reached the app on the mic, the
same stream as the candidate. Flux cannot separate two voices on one stream; nova-3 diarization could. Owner to decide.

## Answers: fixes from the owner's real interview (2026-12-14, Windows + phone)

The owner's recruiter call (phone call audio through TextNow) went wrong in four places. All checked on the live model.
1. NormalizeInterviewerQuestion: "in your next tool/roll/rule/goal" becomes "in your next role"; "star/celery/stellar
   expectations" becomes "salary expectations" (so the salary format is used). The prompt line alone did not fix
   "next tool" once an earlier answer talked about agent tools.
2. Facts block: "Asked about a company that is not listed, say you did not work there" answered "What do you currently do
   at Venison Bank?" (the bank's name misheard) with "I didn't work at Venison Bank." Now: asked whether you worked at an
   unlisted company, say you did not; asked what you do or did at an unlisted name, the name was misheard, answer about
   the current job and do not mention the name.
3. Salary formats add: "Speak of the pay for the role being interviewed for, never the candidate's current job title."
   (it said "a senior Java developer" in an AI Agent Engineer interview).
4. MORE TO SAY bullets: a line already starting "• " or "- • " showed "• •". The bullet regex now takes any run of
   leading markers to one "• ".
Mac: port 1 to 3 into the prompt builder, and 4 wherever the MORE TO SAY lines get their bullets.

## Answers: a misheard plain word is read as the interview word (2026-12-14, Windows + phone)

Owner's session: "What are you looking for in your next role?" arrived as "next tool" and the answer was about a tool;
"salary expectations" arrived as "star expectations". PromptBuilder's speech recognition rule now adds three lines:
a word that makes no sense in an interview question is the interview word it sounds like ("next tool"/"next roll" is
next role, "star expectations" is salary expectations, "current goal" is current role). Live model: before, a tool
answer; after, a next role answer; "What tools do you use" and "Which tool for CI/CD" still answered as tools.
Mac: add the same three lines after the "go lang is Go" line in the system prompt.

## Speech: more tech words; Flux gets all 100 slots (2026-12-13, Windows)

_DEEPGRAM_BUILTIN_TERMS in speechmatics_engine.py: plain English words (latency, schema, relocation, hybrid, notice
period...) removed, often misheard tech names added (Ansible, Airflow, Databricks, Snowflake, PySpark, LangChain, RAG,
PyTorch, Helm, Jira, MySQL, RabbitMQ...). Flux limits the NUMBER of terms: 100 accepted, 101 refused (HTTP 400),
length does not matter, so Flux now sends 100 (DEEPGRAM_FLUX_MAX_KEYTERMS) instead of 84. nova-3 unchanged (150 terms,
900 bytes). Live on Flux, quiet voice: "Ansible" came back as "OnSQL" with the old list and right with the new one.
Mac: same engine file; take the list.

## Speech: Windows back on Flux (2026-12-13, Windows)

The owner compared nova-3 and Flux with his own voice (lid open) and chose Flux, so Windows sets
REPLYSIS_DEEPGRAM_MODEL=flux again (revert of 7e9820f). The earlier "Flux mishears me" was his laptop lid closed over
the built-in mic and a loud GPU fan. Flux needs the shorter keyterm list (b48bcb5, 640 bytes; 900 refused with HTTP 400).
Mac: no change asked; Mac stays on nova-3 unless the owner says otherwise.

## Listening: a pause no longer restarts the speech engine on a noisy mic; Settings shows the chosen mic (2026-12-13, Windows)

Owner: "if I speak, pause and speak, it is not taking". On his Intel mic array (+15 dB in Windows) the room reads about
1200, over the engine's fixed 400 "MIC SIGNAL DETECTED" level, so the app saw talking all the time; after each 15 s pause
SpeechHealth saw "speech but no words" and restarted the engine (log 20:24:34, 20:26:00), losing what came next.
speechmatics_engine.py: talking is now amp > max(400, 2.5 x the mic's room level), the room level being the 20th
percentile of the last 80 chunks (_mic_voice_level, tests/engine/test_mic_voice_level.py). Quiet rooms unchanged.
SettingsWindow: the saved mic is found by name (MicListPosition), not by device number: Settings showed "CABLE Output"
while the app used his Intel mic, and Save would have moved him to the cable. Mac: same engine file, take it.

## Speech: tech words list no longer crowded out by the resume (2026-12-13, Windows)

Owner, on 1.0.56: "I am saying git and GitHub, it takes other words". His session text: "guitar and guitar", "git card",
"Springwood" for Spring Boot. Cause in speechmatics_engine.py _deepgram_keyterms: 50 resume words went first inside a
480 byte budget, so a real resume used it all and Git, GitHub, Java, Spring Boot, Kafka were never sent ("Git" was not
in the list at all). Measured live on nova-3: 1200 bytes of keyterms accepted, 1300 refused (HTTP 400). Now: 40 resume
words, then the whole shared list (Git, GitHub, GitLab, Bitbucket added first), then the rest; budget 900 bytes, cap
150 terms, non-ASCII bytes count double. Live, quiet voice plus room noise: old list "How do you use capital with spring
boot?", new list "How do you use Kafka with Spring Boot?". Also a log line "MIC turned down: computer sound is playing"
when the mic is ducked under computer sound, so the next "had to shout" log says whether that was the cause.
The Mac shares the engine file: take the same change. Phone C:\rx sends its own list: check it the same way.

## Answers: sound like a person, nothing invented about using a concept (2026-12-13, Windows)

Owner: "make it sound like a human, not AI generated or robotic". Live answers ended on "This lets us handle high traffic",
"so the same principles apply", ", meaning the server..." and invented "I use a hash map in my current work to cache payment
status lookups". PromptBuilder.cs (mirror in PromptBuilder.swift):
- Shared voice rules: stop after the last real point; never end on This lets us / This matters because / This ensures /
  Overall / which means; no ", meaning" explainers; never "the same principle", "the same idea", "fits naturally",
  "it shows up whenever"; never say you use a data structure, pattern, technique or tool at work unless the facts name it.
- Definition opening: "name the main part once" (the model wrote "The key piece is..."), then one plain sentence on a real use.
- Term not in facts: not even in passing; the link line names a real thing from the facts, never "the same principle".
- MORE TO SAY rule: never a line saying you use the term at work unless the facts name it.
Live, same questions before and after: invented hash map use gone (spoken and MORE TO SAY), summing-up endings 4 to 1.
Phone C:\rx ported, parity 91/91.

## Answers: MORE TO SAY lines are backup sentences to read out (2026-12-13, Windows)

Owner: the lines were topic labels ("How the JVM manages memory with garbage collection") with nothing to say when pushed.
ANSWER SHAPE in PromptBuilder.cs now asks for 2 or 3 bullet lines, each a full spoken sentence of 8 to 22 words in the
answer's voice, read out word for word, never a topic label (example: "The JVM frees unused objects on its own through
garbage collection, so I rarely manage memory by hand."). The format reminder says the same. Mirror in PromptBuilder.swift.
Live, 4 questions: every line a sayable sentence. Phone C:\rx ported, parity 91/91.

## Speech: back to nova-3, Flux removed (2026-12-13, Windows)

Owner: "only if I am shouting it gives accurate". His real mic recording (90 s, deleted after) through both models:
Flux wrote "auto Java" and "anything about your account"; nova-3 wrote "What is Java?" and "Tell me about yourself."
Four times louder did not fix Flux. The app no longer sets REPLYSIS_DEEPGRAM_MODEL=flux, so the engine runs nova-3,
which the Mac has always used: nothing to port. Also: VoiceNeedsTheLine (screen upload pacing) returns false on nova-3,
because speech_lag.txt is written on Flux messages only and "no answer since listening began" held every upload.
If the Mac ever tries Flux, run the same real-voice comparison first.

## Answers: proud project brings in no colleague and no size words (2026-12-10, Windows)

Mac's rerun (same prompts on both platforms) showed "Working with my colleague on the rollout" in 3 of 8 proud project
answers and "dropped dramatically" in 3 of 8. The proud format's last sentence, which invited "my colleague", is now:
"...where a result belongs and the facts give none, say it without a number and without a size word: "cut refund
failures", never "dramatically", "significantly" or "stopped" (live, 2026-12-10: 3 of 8 said "dropped dramatically").
Bring in no other person the facts do not name (live, 2026-12-10: "Working with my colleague on the rollout" in 3 of 8):
no colleague, teammate or manager. One the facts do name is "they", never "he" or "she"."
Live after, 8 runs: colleague 0 of 8, size word 1 of 8, first words 0.31 to 0.60 s. Phone C:\rx 613414e (parity 91/91).

## Answers: no placeholders at all (2026-12-10, Windows)

Owner: "I don't want any placeholders." Every rule that asked the model for a bracketed gap now gives a plain, true,
general line instead (PromptBuilder.cs; mirror each in PromptBuilder.swift):
- Notice period unknown: "I'll confirm my exact notice period" + happy to agree a start date. Fresher/not working: can join on a date that suits the team.
- Other offers: "This role is the one I'm most interested in right now", nothing about other offers.
- Relocation unknown: open to talking about location, happy to discuss details. Work status unknown: can share work authorization details with HR.
- Current CTC unknown: happy to share it with HR (not working: share the last one with HR). Expected unknown: a fair raise in line with the role and market.
- Spoken languages: "I speak English" + languages the facts give. "Do you speak Telugu?" with nothing given: "Let me tell you honestly where I stand with Telugu." only.
- Years with one skill: "I've worked with Kafka" + the role, never a number of years. Which tool/IDE: "I'm comfortable with the usual tools for this and I work in whatever the team uses" (live named IntelliJ before).
- Reaction after a story: never describe it, one "I"/"We" line on what you did next. Impact not given: say what the earlier answer gives and stop.
- Company knowledge: "reading up on the company, would like to hear more about the team's work". Own metric: track it closely, happy to share the latest figure.
- Career gap: took some time away from work, no reason. Hobbies: "Outside work, I make time to switch off and recharge", no activity.
- Feedback: exactly "The feedback I get, I act on quickly. I ask for it after each piece of work and change how I work the next time." (3 of 3 invented praise otherwise).
- Degree/college/company/city/year: "my degree", "my college"... or left out; asked for that very detail: it is on my resume, happy to go through it.
- ScreenAnalyzer: [your example] replaced by "keep it general, never a placeholder in brackets".
- WidenForDetailedAnswers keeps any rule containing "Never write a placeholder in brackets." short; language check looks for "where I stand with ".
Tests: 20 new ResumeGroundingTests ("no placeholder asked for"), InterviewTurnTests point at the new wording; all pass.
Live (gpt-oss-120b, 14 questions + 3 reruns): no brackets in any answer, first words 0.15 to 0.48 s.

## Prompt history: old code was never collapsed (2026-12-10, Windows)

PromptBuilder.HistoryCodeBlock was written with real line breaks inside a verbatim string, and the file is CRLF, so the
pattern needed "\r\n?\r\n" after the fence. Cleaned answers have plain "\n", so an older answer's code was never
replaced by "[code given]" and every later prompt carried it (longer prompts, slower first words after a coding
question). Now `\r?\n`. ResumeGroundingTests: older code collapses, the latest answer's code is kept for "optimise it".
Found by the phone parity port (C:\rx 5e2e180, phone now identical to Windows on 70 turns). Mac: check the Swift
pattern collapses "```python\n...```" in an older turn.

## Answers: no placeholders, disagreement and challenging project stay in the facts (2026-12-10, Windows)

Follows the section below (ddec333). Owner, 2026-12-10: "I don't want any placeholders".

1. Number placeholders are gone from the answer rules: every "write [your number]" now says to say the sentence without a
   number (general rule: "say the sentence without a number rather than choosing one, and never write a placeholder in
   brackets"; "a team of [your number]" became "my team"; the MORE TO SAY section, behavioural, technical, achievement,
   follow-up and screen-free formats likewise). Still left, waiting on the owner: the personal-fact gaps (notice period,
   CTC, years with a skill, degree, college, city, other offers, relocation, work status, languages, hobbies, tool).
2. OwnWorkCheck text is stronger (copy it exactly from PromptBuilder.cs): every step, person, reason, cause, finding,
   difficulty and result must be in the facts; a view with no reason given is just "I thought my way was better"; no
   obstacle, risk, rollback, downtime or trade-off the facts do not give; tie to a project only if the facts do.
3. StoryRequest also matches "What is / What's / Which is the most challenging project / hardest problem / toughest bug
   you have worked on / solved / fixed / faced". These were Technical, whose format asks for "one example or trade-off",
   and every run invented one. Now Behavioral.
4. New Behavioral branch before the "proud" one, for challeng*/hardest/toughest/most difficult: one paragraph, 40 to 70
   words, one piece of work from the facts, what you did, what made it challenging only from the facts.
5. The Behavioral format ends with: when a facts line is the work asked about, tell it and stop, shorter than 90 words.
6. Tests: InterviewTurnTests (4 story phrasings + "the most challenging part of distributed systems" stays non-story),
   ResumeGroundingTests (no [your number] in the request, the challenging format). All CleanerTests pass.

Live (sample resume, real prompts, style-check.ps1 -ResumeMode with): disagreement 5 of 5 clean ("I thought separate
schemas would be safer", no invented cause or project); challenging project 4 of 4 told the real resume line with the
peak sales load as the challenge, no invented colleague, manager or downtime; no "[your number]" in any answer;
knowledge answers unchanged; first words 0.24 to 0.62 s.

Mac: port 1 to 5 into PromptBuilder.swift.

## Answers: never add how or why the resume does not give (2026-12-10, Windows)

Measured on the live answer model (gpt-oss-120b on Cerebras, the app's real prompts, a sample resume whose lines say
only WHAT was done). "How did you fix the memory leak?" got a collection that was never cleared, a bounded cache and an
eviction policy in every run; "Have you mentored anyone?" got alerts the candidate set up; "Tell me about a time you
disagreed" got a reason (contention) and a result. The existing rules name things (tools, numbers, employers) but said
nothing about how and why, which is what the model was filling in.

1. PromptBuilder.BuildMessages: the "describe the approach instead." rule now goes on: "The same for how and why in the
   candidate's own work: a fact says what was done, so never add how it was done, what caused it, what was found, what
   was changed, what anyone said or what it led to, unless the facts say it. When asked how, tell the steps the facts
   name in plain spoken words and the result they give, then stop: a short true answer beats a full invented one, and
   the candidate adds the rest themselves."
2. New PromptBuilder.OwnWorkCheck, placed right before "QUESTION: " (the model reads it last). Copy the text exactly from
   PromptBuilder.cs. Its last sentence ("General knowledge, such as how a tool works, you explain freely") keeps
   knowledge questions as full as before: "How do Kafka consumer groups work?" was unchanged.
3. BuildStoryBlock: the list of things not to supply when a story is silent now also names a fix, a code change, a
   reason, what anyone said and an outcome.
4. No new placeholder anywhere (owner: no placeholders).
5. tests/CleanerTests/ResumeGroundingTests.cs: 4 new cases. All CleanerTests pass.

Live result, 2 to 3 runs per question: memory leak fix stayed generic (heap dumps, load test, released the references)
instead of an invented cause; mentoring stayed to the resume line in every run; knowledge answers unchanged; first words
0.19 to 0.43 s, same as before. Still not perfect: "disagreed with a colleague" names a reason (contention) in about 2
of 3 runs, and "most challenging project" can still name difficulties. Better, not solved.

Mac: port 1 to 3 into PromptBuilder.swift (same strings). The phone app (C:\rx src/core/prompt.ts) has 1 and 2.

## Engine: a turn is never judged on the previous turn's sound (2026-12-02, Windows)

Found in the smoke test of the 1.0.55 build. Someone in the room (heard by the microphone only) spoke about a second
after the interviewer's question and was sometimes labelled the interviewer. Auto then took their words as the rest of
the question ("Continuation") and redid the answer with them in it.

Cause, in speechmatics_engine.py _turn_source: a Flux turn's audio window starts exactly where the previous turn's ended
(measured: question 42.32 to 45.12 s, next turn 45.12 s onward), and the engine counts 100 ms chunks from 0.3 s BEFORE
the window's start. That look back reached into the end of the question, and two loud chunks of computer sound there
made the next speaker the interviewer.

1. _note_turn_end(turnmap, end_s) records where a finished turn's audio ended (turnmap["prev_end"]). Called after
   _print_source at the Flux EndOfTurn (audio_window_end) and at the nova-3 speech_final (end_s).
2. _turn_source: when the turn starts at or after that end (within 50 ms), the look back stops at it. The first turn,
   and a turn whose window starts late, still look back 0.3 s as before.
3. The interviewer is unchanged: Zoom or Meet sound comes from the computer, and the interviewer's own turn window
   still holds it, so their question is still the interviewer's. The interviewer talking over the candidate is still
   the interviewer.
4. tests/engine/test_turn_source.py runs the engine's own functions on the measured case (7 cases). Run it with
   py tests\engine\test_turn_source.py.
5. Smoke test step 1d now plays a room voice into the microphone only, 0.3 s, a question, 0.7 s, the room voice again,
   waits 6 s after the answer, and passes only with exactly one answer and no "Continuation".

Real app check (lean 1.0.55 with both fixes, silent): 14 of 14. The room voice before and after the question was
the candidate, the question the interviewer, one answer (first words 357 ms), no Continuation.

Mac: the Mac engine is the same file; if it was ported, port both functions and the call sites.

## Auto: a pause between two people is nobody's pace (2026-12-02, Windows)

Found in the smoke test of the 1.0.55 build. A voice in the room (heard by the microphone only), 1.2 s of quiet, then
the interviewer's "What is Java?". Auto learns the longest pause a speaker takes inside a sentence and waits 1.3 times
that before answering a finished question, so slow speakers are not cut off. The 1.2 s between the room voice and the
interviewer was learned as the interviewer's own pause, so the finished question waited about 1.5 s instead of 0.25 s.
The room voice came back inside that wait, the turn became the candidate's ("not answered while an interviewer is
present"), and after the next pause the question was set aside. It was never answered.

1. AutoTurnRules.PauseWasInsideOneTurn(speakerChangedTicks, previousChange, pauseEnded): a pause counts as pace only
   when no change of speaker was named from 100 ms before it began to 150 ms after it ended. The engine writes a new
   speaker's first words to latest.txt a moment BEFORE it prints ">>> SOURCE ...", so the check waits those 150 ms
   (PaceSampleSettleMs) instead of reading the speaker at the instant the words appear.
2. The app records when the engine names a different speaker (_lastSpeakerChangeUtcTicks). A pause sample waits as
   pending and is counted (CommitPendingPace) on the next transcript change or Auto check once 150 ms have passed;
   TrySubmitAutomaticTurn commits it before it works out the wait. Log when one is set aside: "A pause between two
   speakers was not taken as the speaker's pace."
3. Smoke test step 1d plays: a room voice into the microphone only, 1.2 s, a question, 0.9 s, the room voice again.

Mac: check whether the Mac app learns a pause across a change of speaker; if it does, the same rule applies.

## Screen read: F8 answers from the view already sent ahead (2026-12-02, Windows)

While watching the screen, the app sends the screen ahead whenever it changes and the server reads it then (stage one,
1.0 to 1.6 s on a coding screen). F8 never used that: it always took and uploaded a new picture, so every F8 paid for the
read again (server log: read=now on every F8). Now F8 first checks whether the screen still shows what was sent ahead,
and if so sends only that id.

1. ScreenAnalyzer keeps a second, finer fingerprint of every capture (LastCaptureFineSignature: 64 by 36 cells, 64
   greys) beside the coarse one. SameScreenClosely allows at most 2 cells to differ (a blinking caret, a ticking timer);
   a typed word or a new short line is a different screen (checked on rendered editor pixels in the tests).
2. The fine fingerprint of the view behind the held id is kept when it uploads (_uploadedFineSignature, cleared with the
   screen session).
3. F8 on the whole screen (not F7 or F9): a signatures only capture (about 90 ms, no encode). If it matches, and the held
   id is still usable and shows the newest capture, the request carries imageIds with that id (the words, on a slow
   line) and the id is spent. Otherwise F8 reads fresh exactly as before. The picture sent ahead is kept for the one
   retry. Log: "F8: the screen matches the view sent ahead Ns ago" or "the screen changed ... (N cells differ ...)".
4. Measured on the eleven test screens through the real server, F8 pressed 9 s after each screen appeared: every press
   reused the view, server read=ahead waited=0ms. First words: Merge Intervals in Java 1680 to 428 ms, Longest Substring
   in Python 1857 to 463 ms. Non coding screens (aptitude, chat, inbox, system design) gain little (1.0 to 1.3 s): the
   server answers those from the picture with the vision model, not from the read. Four screens still get the canned
   "scroll down" answer until the server fix from 2026-12-01 is deployed.
5. Limit found, not changed: the server reads ahead at most 6 views a minute per person (SCREEN_PREREAD_PER_MINUTE).
   Past that a reused id is read when F8 arrives (read=now), which is still no slower than before (no upload).
6. Developer builds only: REPLYSIS_PREPARE_SHOTS=1 runs the reader without the microphone or listening, turns watching
   on for that run without saving it, and listens for a test F8 (named event Local\ReplysisTestF8) that leaves the focus
   where it is. The on screen button brings the window forward, which redraws window shadows and title bars, and the
   fine check then rightly calls it a different screen (81 cells, each by 1 to 3 greys).

Mac: worth doing if the Mac app sends the screen ahead while watching: keep a fine fingerprint with each upload, compare
on F8, send the id when it matches. No server change needed.

## Screen read: eight fixes (2026-12-01, Windows)

Found by running F8 on eleven realistic interview screens (LeetCode, HackerRank Java, SQL, MCQ, aptitude, system design
doc, a VS Code bug, a chat, an inbox, a small dark editor, CoderPad with two questions) and a review of the code.
Mac: please check each in your own screen read.

1. Code under SOLUTION came back as a private placeholder character. TransformProseOnly put a fence away, then put the
   SOLUTION section holding that fence away again, and restored oldest first, so the fence was never put back. Restored
   newest first now.
2. The long dash rule in PostProcess had been saved in the wrong encoding, so it matched the curly quotes instead of the
   dashes and every quoted word got a comma after it. Written as escapes now (backslash u2014 and u2013); same for the heavy rule.
3. TRADE-OFF was not seen as a title (the hyphen), so it ran on from the section above. Titles may hold a hyphen.
4. Titles left in the answer box (Answer, Why, Scope, Design, Trade-off, Structure, What this is, Do this) show in normal
   case, display only (owner: no caps labels). Only a whole line that is exactly one of these titles changes.
5. What follow-ups get as "the screen" (CleanContent) used the old markdown rules over code: ListNode* lost its star,
   **kwargs its stars, user_id its underscore. It goes through the code-safe clean up now. The follow-up note keeps the
   SCREEN NOTES whole (it was a plain 2,000 character cut that dropped them whenever code came first; now 3,200 with the
   notes first) and says how long ago the screen was read instead of always "moments ago".
6. A question asked straight after the screen changed was answered from the previous screen: the old id still looked
   fresh while the new picture was uploading. A capture serial now says whether the held ids show the newest capture; if
   not, the question carries the newest picture itself. Older scrolled views past the id lifetime are no longer sent.
7. The shrink size followed a flag only F8 set, so after any F8 an F9 or region shot went out at 1365x768 (the size that
   once lost a red Compile Error). It is decided from the capture's own size now (short side 900 or more gets the roomy
   caps), which also covers a maximised window.
8. Asking whether the Windows text reader exists waited on the lock a reading holds (0.3 to 1 s, the window frozen). Two
   locks now, and no lock once the reader exists. Also: F8 asks the background upload to step aside, and an F8 answer
   that stops part way keeps what arrived instead of replacing it with the error.

Server (not deployed yet, needs the owner's yes): the canned "Let me scroll down and read the constraints" answer is gone
(it fired on four of eleven screens, none with a constraints section, and was charged); the model now assumes the usual
bounds and says so. And the spoken question is found in a prompt with Windows line ends (it was passing the whole prompt
as "the question"). If Mac builds its prompt with plain line ends, the second one only affected Windows.

Tests: ScreenAnswerCleanTests, ScreenReadSafetyTests (new). StealthPointerTests now fails only on a hand pointer, not on
Windows' busy pointer while a program starts.

## The pointer stays a plain arrow while Replysis is hidden (2026-12-01, Windows)

Found by the owner testing 1.0.55 on the second laptop: a hidden window is not in the screen share, but the mouse pointer
is. Over a Replysis button it turned into a hand (a text bar over a text box), so the interviewer saw a hand floating over
empty desktop and could tell something was there. While stealth is on, WindowStealth.KeepPointerPlain sets the app wide
pointer to the plain arrow over every window and popup; the guard's once a second sweep keeps it in step and turning
stealth on or off applies it at once. With stealth off each control shows its own pointer again. New test StealthPointerTests
shows a hand button under the pointer (the mouse is never moved) and reads what Windows draws: hand before, arrow after.
Mac: the same applies to NSCursor (pointing hand, I-beam) over a window hidden from capture; please keep the arrow there too.
## Owner decision: the top bar badge rounds down (2026-12-01, Windows)

The answers badge showed thousands with one decimal rounded to nearest, so 1,950 answers read "2.0k", more than the person
has. PlanFacts.AnswersShort now rounds down to a tenth: 1,950 and 1,999 show "1.9k", 1,000 shows "1.0k". Only the text
changes; the top bar's layout is untouched. Mac: please do the same.

## Owner decision: no answer count for paid plans in the credits window (2026-12-01, Windows)

The credits window said "500 answers each month" (Pro) and "1,500 answers each month" (Max), against the no-numbers rule
for paid plans. PlanFacts.AllowanceText now says "Answers refill each month" for both; the free, trial and practice lines
are unchanged, and the person's own balance still shows. The test that asserted the counts now asserts no digits. The
website's check-sync.mjs still reports all in sync. Mac: please make the same change.

## Owner decision: labels in normal case, not capitals (2026-12-01, Windows)

The owner chose to drop the all-caps labels (the copy rule: no caps labels). 30 labels changed, text only, no colour, size
or style: setup panel (Company, Job description, Work type, Work authorization / Notice period, Can start / Other offers,
Where), answer area (AI answer, STAR method, Solution, Conversation, Saved resumes), Settings sections (Privacy, Listening,
About), Sessions (Interviews; tags From screen, Behavioural, System design, Coding, General; AI answer), the answer window
(Them), credits (Answers) and the sign-in window (Replysis, AI interview copilot, Replysis answer, Resume grounded, Free
answers to try it, No card). Left as they are: the status beside the mic in the top bar (READY, LISTENING, THINKING ...),
because the top bar is locked. Mac: please do the same.

## Owner decision: answers are always in English, Hinglish questions too (2026-12-01, Windows)

The owner chose English. The system prompt said "natural spoken English", yet live a Hinglish question sometimes got a
Hinglish answer ("Mere paas total paanch saal ka experience hai", "Nahi, mere paas abhi koi aur offer nahi hai", once
Devanagari). The system line now says "even when the question is in Hindi or Hinglish", and a Hinglish question's format
adds "answer in English only, never in Hindi, Hinglish or Devanagari". Live after: 6 of 6 Hinglish questions answered in
English. Mac: please do the same.

## Hinglish work habits with "Aap" in front (2026-12-01, Windows)

"Aap pressure mein kaise kaam karte ho?" missed the Hinglish work habit reading because of the "Aap" in front, and "Aap
team mein kaise kaam karte ho?" read "How do you work in team?", missing the "in a team" rule. Both were technical
questions: live, pressure brought in "the existing monitoring and retry logic" and once "during peak sales periods", team
named Java, Spring Boot and Kafka. A leading "aap" or "tum" is now allowed, and team-like words get "a". Live after: 67 to
81 words about the person, no tools, no invented event. Mac: same if it has the Hinglish step.

## "Shift to Bangalore" is relocation, not a working shift (2026-12-01, Windows)

A sweep of 35 Hinglish questions found a regression from the work condition rule below: "Kya aap Bangalore shift kar sakte
ho?" (can you move to Bangalore) got the plain "fine with it" answer for a working shift, and "Can you shift to Bangalore?"
and "Are you willing to move to Pune?" missed the relocation gap too. "shift" alone no longer counts as a working condition
("shifts", "night shift", "rotational" still do); "shift to", "move to" and the Hinglish "X shift kar sakte ho" are
relocation, which leaves "[your relocation answer]" unless the setup panel gives a location. Live after: 3 of 3 relocation
gaps; "Are you comfortable working in shifts?" and "Night shift kar sakte ho?" still a plain yes. Mac: same if it has these
rules.

## Hinglish years-of-experience questions (2026-12-01, Windows)

"Total kitne saal ka experience hai?" was read as a skill called "total kitne saal" (live: "Total kitne saal is a way to say
how many years of professional experience someone has"), and "Kafka mein kitne saal ka experience hai?" got "roughly five
years", the total. The Hinglish typing step now reads the total question as "How many years of experience do you have?" and
"X mein/pe kitne saal ka (kitna) experience hai" as "How many years of experience do you have in X?", so they get the
formats below; the skill keeps the question's own casing in the gap ("I've worked with Kafka for [your number] years").
Live after: Kafka and Spring Boot gaps, Python careful, the total "five years" from the facts. Mac: same if it has the
Hinglish step.

## Years with one skill are a gap unless the facts give them (2026-12-01, Windows)

With facts "Backend engineer, 5 years. Java 17, Spring Boot, Kafka, ...", "How many years of experience do you have in
Kafka?" got "about five years", the total years given as Kafka's; "How much experience do you have with AWS?" added "S3 and
RDS"; and "... in Python?" said "I have zero years of experience in Python". A how many years / how long / how much
experience question about one skill now starts "I've worked with X for [your number] years" unless the facts or the earlier
answer give that skill's years, and a skill the facts do not name gets round 90's careful answer instead of a flat zero.
The total years ("How many years of experience do you have?") are answered from the facts as before. Live after: 6 of 6
gaps, no S3 or RDS, Python careful, the total "five years". Mac: same if it has round 90's rule.

## A vendor's name in front of a skill no longer hides it (2026-12-01, Windows)

"Have you used Apache Kafka?", "Do you know Amazon EKS?", "Have you used Spring Framework?" and "Do you know Oracle Java?"
all got the answer for a skill the facts do not name, though Kafka, EKS, Spring Boot and Java 17 are the candidate's own
stack: live, Kafka was explained to someone who runs it, and EKS ended "In my own work I have used AWS". FactsNameSkill()
now also tries the name with a vendor in front (Apache, Amazon, AWS, Microsoft, Google, Oracle, IBM, Adobe, Meta) or
"framework / platform" after it set aside. Live after: a yes from the real work for all four; Excel and Apache Spark, not in
these facts, keep the careful answer. Mac: same if it has round 90's rule.

## An unnamed skill whose name the facts partly give points at that work (2026-12-01, Windows)

A recruiter whose facts say "sourcing on Naukri and LinkedIn" asked "Have you used LinkedIn Recruiter?" got the closing line
"In my own work I have used Zoho Recruit" 2 of 2. When a word of four letters or more from the skill's name appears in the
facts (not a generic word like tool or platform), the answer is told that work is the closest. Live after: "In my own work
I have sourced candidates on LinkedIn" 2 of 2; "Do you know Workday?" unchanged. Mac: same if it has round 90's rule.

## Hinglish own-practice questions get the own-practice format (2026-12-01, Windows)

"Aap apni services kaise deploy karte ho?", "Apna code kaise test karte ho?" and "Production mein services kaise monitor
karte ho?" were general questions and named JUnit, CloudWatch, Helm, Elasticsearch, Kibana and Prometheus, none in the
facts. The Hinglish typing step now reads "(apni) X kaise deploy/test/monitor/... karte ho" as "How do you <verb> your X
(in production)?", which gets the own-practice format (tools described by what they do). "Tight deadlines ko kaise handle
karte ho?" reads as before. Live after: 60 to 73 words, no product names but Docker once. Mac: same if it has the Hinglish step.

## Hinglish work conditions get the plain answer (2026-12-01, Windows)

"Weekend support kar loge?", "Night shift kar sakte ho?", "Rotational shift mein kaam kar sakte ho?" and "On call rehna
padega, chalega?" were general questions and missed the work condition format; live, "Weekend support kar loge?" once
said "we're on call for weekend incidents and we handle any alerts that come up". The Hinglish typing step now reads "X
kar sakte ho / kar loge" and "X rehna padega, chalega" as "Are you okay with X?" when X is a working condition (shifts,
nights, weekends, on call, travel, office days). Live after: 9 of 9 a plain yes, nothing about having done it. Mac: same if
it has the Hinglish step.

## Hinglish tool choices get the choice format (2026-12-01, Windows)

"Quick script ke liye kaunsi language use karoge?", "Caching ke liye kya use karoge?" and "Chat app ke liye kaunsa database
best hai?" were general questions: live, Java "since that's the language I work with daily" in 40 words, and "we store
lookup tables and recent order states in Redis", which nobody said. The Hinglish typing step now reads "X ke liye
kaunsa/kya Y use karoge" as "Which Y would you use for X?" and "X ke liye kaunsa Y best hai" as "Which Y is best for X?",
with "kaunsi", "konsi", "karoge", "karenge" as Hinglish markers, and the choice check reads the English. Live after: 56 to
73 words, each with a trade-off. Mac: same if it has the Hinglish step.

## Tool choices asked with "to" get the choice format too (2026-12-01, Windows)

Round 87's choice format caught "Which database would you use for analytics?" but not "... to <do something>". Live:
"Which language would you pick to write a quick script?" picked Java "because it's already in our stack" in 29 words, and
"What would you use to cache API responses?" (a general question) told "we cached order status calls and cut the
downstream service calls dramatically". The choice check now takes "for" or "to", applies to general questions too, says
to tell nothing as having happened, and leaves out questions about a person ("What three words would you use to describe
yourself?") and about an approach ("What approach would you use to debug a memory leak?"). Live after: 57 to 78 words, each
with a trade-off, no invented event. Mac: same if it has round 87's format.

## What an incident did to customers or the business is a gap (2026-12-01, Windows)

After a story that said only "some orders were written twice", 6 of 6 impact follow-ups made the impact up: "got charged
twice", "we reached out to clarify and cancel the extras", "accounting mismatches and required manual reconciliation",
"extra support tickets". A question about the impact on customers, users or the business (English or Hinglish) now gets 1
to 2 short sentences: what the earlier answer gives, then "[the impact on customers]" or "[the business impact]", unless
the earlier answer or the facts already say it. Detailed keeps it short. Live after: 7 of 7 ended on the gap, no charges,
refunds, tickets or reconciliation. Mac: same if it has the reaction gap.

## More Hinglish follow-ups after a story (2026-12-01, Windows)

After the same failure story: "Manager ne kya bola?" said "I don't have the exact wording of what the manager said" (the
English question leaves "[how they reacted]"), and "Phir kya hua?", "Result kya tha?" and "Dobara aisa na ho uske liye kya
kiya?" made up a backfill of the orders and a Redis key store. These are now read as "What did your manager say?", "How did
your client react?", "What was the result?", "What happened next?", "What was the impact on the customer?" and "How did you
prevent it from happening again?"; "What happened next/then", "What was the result / impact / root cause" and "How did you
<verb> it" count as follow-ups in English too. Live after: "[how they reacted]" 2 of 2, no backfill. Not solved: the
customer impact answer still invents "extra support tickets", in English as well. Mac: same if it has the Hinglish step.

## Hinglish follow-ups after a story are follow-ups (2026-12-01, Windows)

After a failure story, the Hinglish follow-ups were general questions and guessed: "Team mein kitne log the?" got "a
handful of engineers and a product owner", "Usme kitna time laga?" "about a day", and "Kitne orders affect hue?" was
answered with the daily order volume. The Hinglish typing step now reads "kitna time laga", "team mein kitne log the",
"kaise fix kiya" and "kitne X affect hue" as their English questions, the follow-up check reads the English too, and
"were affected / impacted / involved" counts as pointing back ("How many orders were affected?" was missed in English as
well). Live after: "[your number] hours", "a team of [your number] engineers", "[your number] orders were affected".
Mac: same if it has the Hinglish step.

## Detailed answers no longer ask for an example outside stories (2026-12-01, Windows)

The Detailed stretch (160 to 230 words) asked for "one concrete example where the verified facts support it", and the
live model read that as leave to make one up: "How do you handle tight deadlines?", "... a disagreement with a teammate?"
and "How do you prioritize your work?" each told an event nobody gave, 6 of 6 ("we needed to ship a new payment validation
change within a week", "a spike in order errors during a promotion ... hot-fix"). Only story questions keep the example
now; everything else gets more how and why and never tells an event, incident, release, deadline or decision the facts do
not give. Live after: 0 of 6 invented events. Mac: same if it has a Detailed setting.

## Detailed follow-ups keep their gaps (2026-12-01, Windows)

After a failure story with Detailed on, follow-ups were stretched to 60 to 90 words and guessed what the story never said:
"How long did it take?" got "It took roughly four hours" and "an event-ID check against Redis". Without Detailed the same
question left "[your number] hours" 3 of 3. A follow-up (drill-down) in Detailed now gets 30 to 60 words: the exact fact,
then how it came about, from the earlier answer and the facts only, with [your number] for any figure they do not give.
Live after: 6 of 6 kept the gap, 30 to 42 words. Mac: same if it has a Detailed setting.

## Detailed answers stretch the proud and own-practice answers less (2026-12-01, Windows)

With Detailed on, the 160 to 230 word stretch and its "one concrete example" brought back what the proud project and
own-practice formats had taken out. Live: "a Helm chart" and "a blue-green rollout" for deploying, an incident nobody had
("a rise in database timeout errors ... a connection-pool exhaustion issue") for monitoring, "fraud checks" and "reduced
failed payments" in the proud project. These two formats now get 90 to 130 words in Detailed, with more how and why and no
added example, incident, number or tool. Live after: 101 to 122 words, no Helm, no invented incident. Mac: same if it has
a Detailed setting and these formats.

## Developer basics get a plain yes; "No MORE TO SAY" comes off whole (2026-12-01, Windows)

Two things from one live run with a 5 year Java engineer. "Do you know OOP?", "... multithreading?", "... Git?", "Have you
worked with REST APIs?" got the answer for a skill the facts do not name ("Git is a version control system ... In my own
work I have used Spring Boot"): the basics of a developer's own field (OOP, threads, design patterns, data structures,
algorithms, REST, APIs, Git, unit tests, debugging, SOLID, SQL) now get the normal yes when the facts show software work,
and keep the careful answer otherwise (a support executive asked about OOP). And "Have you worked with microservices?"
ended "\n\nNo MORE TO SAY"; the bare heading came off later and left "No" as the last line. An empty MORE TO SAY said in
words ("No MORE TO SAY", "MORE TO SAY: None", "(none)") now comes off whole. Live after: "Yes, I know Git. I use it daily
for version control"; MongoDB still careful. Mac: same if it has these rules.

## The unnamed skill answer ends on one real piece of work (2026-12-01, Windows)

Round 90's answer for a skill the facts do not name still stretched. Live, a fresher (Python, Flask, a Node.js internship)
asked "Have you used Docker?" got "In the Node.js API internship we ran the service inside such a container", and MySQL
"we wrote SQL queries for the Node.js REST APIs". The second sentence now starts "In my own work I have" and names the one
closest piece of work or tool the facts give. "My own work has been" was tried first and read the whole stack out ("My own
work has been PostgreSQL"). Live after, fresher and engineer: 0 of 8 claimed the skill, 24 to 33 words, for example "In
my own work I have used PostgreSQL for relational data storage." Mac: same if it has round 90's rule.

## "Aapne Kafka kahan use kiya hai?" asks where, not whether (2026-12-01, Windows)

A checkpoint of the 45 standard questions after rounds 83 to 98 found one regression, from the Hinglish shapes added
below: "Aapne Kafka kahan use kiya hai?" (where have you used Kafka) was read as "Have you used kafka kahan?", and "kafka
kahan" is not in the facts, so Kafka itself got the answer for an unknown skill. The where shape is now "Where have you
used X?", and a Hinglish question word is never read as part of a skill. Live after: the Hinglish and English questions
get the same format and answer ("I used Kafka as the event backbone for the payments and orders microservices"). Mac: same
if it has the Hinglish shapes.

## Spoken languages the facts do not give are a gap (2026-12-01, Windows)

With a support executive whose facts give English only, the live model made up languages both ways: "Do you know Hindi?"
got "Yes, I'm comfortable speaking Hindi", "Can you speak Tamil?" "I can speak Tamil", "Can you handle calls in Telugu?"
"No, I only handle calls in English", "How many languages do you speak?" "I speak English fluently". A question about a
spoken language the facts do not name now gets exactly "My Hindi is [your level in Hindi]."; "Which / how many languages
do you speak?" gets "I speak English and [your other languages]." (plus any the facts give). English, a language the facts
give, and programming languages are answered as before; Detailed keeps it one sentence. A first version that only asked
to start with the gap was filled in after it 4 of 6 times. Live after: 8 of 8 exactly the sentence, Hinglish included.
Mac: same if it has these questions.

## The model's own format note is taken off the end of an answer (2026-12-01, Windows)

Live, a support executive asked "Have you handled escalations?" got "Yes, I handle escalations ... targets.\n\n(Note: No MORE
TO SAY section needed.)". Nothing removed it, and its "MORE TO SAY" was read as the section heading, so the answer would
show "(Note: No" and "section needed.)" as the extra points. AnswerClosers.StripFormatNotes() now takes a closing line off
when it is a note ("Note:", "(Note:", "N.B.:") about the format (MORE TO SAY, format, word count, bullets, instructions,
"kept it short"); a note about the subject, or one inside a paragraph, stays. Also: "Have you used a CRM?" looked for "a
CRM" and missed "CRM (Salesforce Service Cloud)" in the facts; leading a, an, the, any are dropped (live after: "Yes, I
work with Salesforce Service Cloud as our CRM"). Mac: same if its answer clean-up keeps such notes.

## Speed guard for the prompt build (2026-12-01, Windows, test only)

After tonight's new checks (drill-down, skills, tools, work conditions, Hinglish shapes), the prompt for one answer is built
in 1.7 ms with six earlier turns, and judging one heard update takes 0.86 ms (0.66 ms in round 51). A test now fails if
the prompt build passes 20 ms. Nothing to port; Mac may want the same guard on its own prompt builder.

## Detailed answers keep the work condition and unnamed skill formats short (2026-12-01, Windows)

With Detailed answers on, yes or no answers are stretched to 60 to 90 words, and that undid two of tonight's fixes. Live:
"Are you okay with weekend support?" said "In my current role we run an on-call rotation ... Alerts go through
CloudWatch", and "Are you okay with night shifts?" "I've already adjusted my schedule ... coordinating handoffs with
teammates across time zones". Work condition questions and the answer for a skill the facts do not name now keep their
own length when Detailed is on, like relocation and work authorization already did. Live after, Detailed on: a plain yes,
6 or 7 words, nothing invented; MongoDB still explained and linked; "Have you used Kafka?" still 62 words. Mac: same if it
has a Detailed setting.

## Own-practice answers describe tools by what they do (2026-12-01, Windows)

Follow-up to the note below. "How do you deploy / test / monitor / version your ...?" still named tools the facts never give
in about 5 of 8 (kubectl, AWS Parameter Store, JUnit, Testcontainers, CloudWatch, OpenTelemetry). These questions now get
their own format: one paragraph, 50 to 80 words, the approach and why, the way you would tell a colleague, naming only
tools the facts name and describing anything else by what it does, never adding a step to fill the answer. A step by step
version with [your tool] gaps was tried first and was worse (four gaps in one answer, invented steps such as "store the
version in Redis"). Live after: 68 to 80 words; "the standard test framework", "the cloud monitoring service"; only Docker
(2) and OpenAPI (1) named. Mac: same if it has the own-work format.

## "How do you deploy your services?" is about the candidate's own work (2026-12-01, Windows)

"How do you deploy / test / monitor / version your services, code, APIs?" went to the technical format. Live, 6 of 10
answers gave something the facts never give: "runs a Helm chart", "Prometheus ... Grafana ... I use these tools in my
current work", and events that never happened ("an alarm on high latency let us spot a Kafka consumer slowdown", "we
added a new v2 endpoint when we introduced a required field"). "How do you <verb> your <services/code/APIs/...>" now counts
as the candidate's own work and gets that format (facts only, stay general where they are silent). Live after: no invented
events; tool names are still guessed in about 5 of 8 (kubectl, Testcontainers, CloudWatch), not yet solved. "How does
Kubernetes deploy pods?" and "How do you handle failures in microservices?" stay technical. Mac: same if it has the
own-work format.

## A skill asked by another name counts as in the facts (2026-12-01, Windows)

Round 90's answer for a skill the facts do not name was reached by skills they do name in another way. Live, with Java 17,
Spring Boot, PostgreSQL and AWS (EKS) in the facts: "Have you worked with Springboot?" said "the typical environment where
Spring Boot would be used", "Do you know Kubernetes?" "which can be managed by that kind of orchestration", and Postgres,
K8s and Amazon Web Services the same: a Spring Boot developer sounding as if they never used it. FactsNameSkill() now
finds the skill written any way ("Springboot", "NodeJS", "Spring-Boot") and through names that include it (EKS shows
Kubernetes and AWS, PostgreSQL shows SQL, Redis shows caching, Kafka shows messaging; one way only, and "Java" is never
found in "JavaScript"). Live after: all six a plain yes from the real work; MongoDB still explained and linked. Mac: same
if Mac has round 90's rule.

## Hinglish tool and skill questions reach the same formats (2026-12-01, Windows)

The Hinglish questions missed the two rules below. Live: "CI/CD ke liye kaunsa tool use karte ho?" said "AWS CodePipeline
... CodeBuild", "Monitoring ke liye kya use karte ho?" "AWS CloudWatch", "Kya aapne Docker use kiya hai?" a flat "Nahi". The
Hinglish typing step now reads "X ke liye kaunsa/kya ... use karte ho" as "Which ... do you use for X?", "X use kiya hai"
as "Have you used X?", "Aapko X aata hai" as "Do you know X?", "X mein experience hai" as "Do you have experience with X?",
and "kaunsa", "liye", "karte", "kiya", "aata" now mark a question as Hinglish. Live after: [your tool] for CI/CD and
monitoring; Docker, MongoDB, Python explained and linked to the real work; "Kafka use kiya hai?" still a yes from the
facts. Mac: same if it has a Hinglish step.

## "Have you used X?" for a skill the facts do not name: show understanding, claim nothing (2026-12-01, Windows)

With Docker, MongoDB, Python, GraphQL and Terraform absent from the facts, the live model either claimed them ("Yes, we use
Docker images to package our Java microservices", 2 of 2) or flatly denied them ("No, I'm not familiar with GraphQL", 8 of
8, about 7 words). Both are facts nobody gave, and the flat no ends the answer. AskedSkill() finds the skill in "have you
worked with / used", "do you know", "are you familiar with", "experience with" (not "do you know what ...", spoken
languages or "our company"); if the facts do not name it, the answer is 2 short sentences: what it is, then the closest
work the facts do name, never saying you or your team used it and never a flat no. A skill in the facts keeps the normal
yes. Live after: 0 of 15 claimed use or said no, 31 to 50 words; a few still stretch ("we used similar declarative
scripts"). Mac: same if it has a yes or no format.

## Yes or no answers add no invented past; work conditions get a plain answer (2026-12-01, Windows)

The generic yes or no format said "Direct answer + one detail". Live, 8 of 18 answers to "Are you okay with weekend
support?", "Are you comfortable being on call?", "Are you okay with night shifts?" added a past the facts never give: "In
my current role we rotate through on-call", "have handled production incidents for our payments and orders
microservices". The detail must now come from the facts. Work conditions (shifts, nights, weekends, on call, travel,
overtime, office days, production support) get one plain sentence that you are fine with it and nothing about having done
it, unless the facts mention that kind of work, when one line from them is allowed. Live after: 0 of 10 invented; a
support executive whose facts say night shift calls since 2022 still says so. Mac: same if it has a yes or no format.

## Which tool the candidate uses is a gap when the facts do not name it (2026-12-01, Windows)

With facts that name no such tool, the live model guessed: "What tool do you use for CI/CD?" said "AWS CodePipeline", "What
do you use for monitoring?" "CloudWatch ... SNS notifications", "What do you use for logging?" "SLF4J backed by Logback",
"Which IDE do you use?" "IntelliJ IDEA". A question asking which tool the candidate or their team uses ("what/which ... do
you use", "does your team use"; not data structures, algorithms or approaches) now gets 1 to 2 short sentences: the tool
the facts name, or [your tool] for the candidate to fill in, then one plain line on how it is used. Live after: 6 of 6
unnamed tools left as [your tool]; "Which database do you use?" still says PostgreSQL and caching still says Redis, both in
the facts. Mac: same if it has these rules.

## A tool choice for a stated use is a judgement, not a two sentence preference (2026-12-01, Windows)

"Which database would you use for analytics?", "Which cloud is better for a startup?", "What framework would you choose
for a new REST service?" were preferences ("2 natural sentences, the preference and one reason"). Live: 16 to 26 words,
picked from the candidate's own stack ("PostgreSQL ... on the same data we already store", "AWS ... We already run our
services on AWS EKS"). A preference question that names a use ("would you use ... for", "is best for", "best X for") now
gets one paragraph of 40 to 70 words: the choice that fits that use, why, and the trade-off or when to pick something else.
"Which language do you prefer?" keeps the short preference. Live after: 57 to 71 words, each with a trade-off. Mac: same if
it has a preference format.

## "What project are you most proud of?" is a story, with a format of its own (2026-12-01, Windows)

"What project are you most proud of?", "Which project are you proudest of?" and "What is your proudest moment?" were
general questions: live, 47 words reading the stack out, plus "stayed reliable even during flash sales", which nobody said.
They now route as story requests. With no story saved, the plain story format then gave 99 to 112 words with "calculates
taxes" and "external payment gateways" and never said why, so a question with "proud" gets its own format: one paragraph,
60 to 90 words, the work from the facts, what you did, why you are proud of it, no stack list, [your number] for results.
A saved story still replaces it. Live after: 52 to 72 words, all say why; still 2 to 4 tools named. Mac: same if it has
these rules.

## Drill-down openers need a back reference; past joining is not a start date (2026-12-01, Windows)

The drill-down openers ("which database", "what metrics", "what project", "how long", "when is", "where is", "who is")
caught new questions after any earlier answer. Live: "What metrics do you track for an API?" answered with Spring Boot
Actuator and CloudWatch, neither in the facts. An opener now counts only when the question points back ("did you", "it",
"the team") or is a bare fragment of five words or fewer with no verb of its own ("Which version of Java?", "How many
people?", "Who led the project?"). Also: "When did you join your current company?" was a start date question and its
answer added "My notice period is [your notice period] and I'm happy to agree a start date"; a past joining is no longer
one. Live after: metrics answer names no tools, joining answer is "I joined ... in [year]". Mac: same if Mac has these rules.

## New short questions after an earlier answer are no longer drill-downs (2026-12-01, Windows)

The same drill-down rule as below also caught technical and situational questions: once anything had been answered, any
question of six words or fewer with "how", "what" or "which" in it got "1-2 short sentences, cite the earlier answer".
Live, after one introduction: "How would you design Twitter?" was a 35 word list of the intro's stack, "How do you handle
conflicts?" brought in "Kafka metrics or database logs", "Which is better, SQL or NoSQL?" opened on the candidate's
PostgreSQL. A short question is now a drill-down only when it points back ("it", "that", "did you", "was the", "your
team", "team size") or asks a size or count ("how many", "how big"). Live after the fix: Twitter got a real design, the
conflict answer 68 words with no tools, SQL or NoSQL a real comparison; "How did you scale it?" and "What was the team
size?" still cite the earlier answer. Mac: same if Mac has a drill-down rule.

## Short personal questions after an earlier answer keep their own formats (2026-12-01, Windows)

Once anything had been answered, every question of six words or fewer with "what" or "how" in it was a drill-down, and
the drill-down format ("cite the exact specifics from your earlier answer, tool names ...") came before every personal
format. Live, after one introduction: "What is your dream job?" listed Java 17, Spring Boot, Kafka, PostgreSQL and AWS EKS,
"How would your manager describe you?" listed the same, and the notice, pay, weakness, strengths and hobbies questions all
lost their formats. A question about the person (introduction, weakness, strengths, why this role, pay, notice, dream job,
leaving, career gap, hobbies, feedback, how others describe you, career goals) now stands on its own unless it points back
("you said", "that", "it"). Live: dream job and manager answers name no tools and say "they"; "Which version of Java?" and
"How did you scale it?" still cite the earlier answer. Mac: same if Mac has a drill-down rule.

## Detailed answers no longer stretch the gap answers (2026-12-01, Windows)

With Detailed answers on in Settings, the short gap formats were stretched to 160 to 230 words and padded with what the gap
exists to avoid, live: "The feedback I've had is [the feedback you received]. My manager told me I keep my tone calm ...", a
211 word hobbies answer with four "[your hobby]" gaps, "consistently hit the CSAT targets" after a career gap. A format that
is 1 to 3 short sentences around a gap ([your number], [your hobbies], [what you were doing], [one thing you know about the
company], [the feedback you received], [how they reacted]) now keeps its length when Detailed is on; stories and
explanations still get the longer length. Live: 14 to 28 words, nothing made up; a story still 153 words. Mac: same if Mac
has a Detailed setting.

## Code follow-ups: an honest "already optimal", and complexity about the code (2026-12-01, Windows)

Seven follow-ups after an O(n) time, O(1) space Python answer, live. "Can you optimize it?" printed the same code again as
the optimized version; it now first judges whether the code can be improved: if not, it says so in 2-3 sentences and why
(one pass, every value must be seen), with no code block; if so (a nested-loop two sum), it shows only the improved code and
what changed. "What is the time complexity?" right after code was a technical definition ending "In the services I build
with Java and Spring Boot ..."; it and "How would you test this?" are now follow-ups on the code just given. Java version,
sorting version, duplicates and the sentinel question were already fine. Mac: same if Mac handles code follow-ups.

## OSI layers and REST principles named too (2026-12-01, Windows)

Six more named-set questions measured live: joins, HTTP methods, access modifiers and types of polymorphism named every part
every time; one "Explain the OSI model." answer named 3 of the 7 layers and one REST answer 4 of 5. Both join the named sets
(the seven layers; client-server, stateless, cacheable, uniform interface, layered system, optional code on demand). Live:
OSI 5 of 5 with all seven, REST 2 of 2. Mac: same if Mac builds its own technical prompts.

## SOLID, ACID, CAP and the OOP pillars are named, in order (2026-12-01, Windows)

A rerun of the 45 question set found one SOLID answer that named no principle, put them in the wrong order and described
the fifth wrongly (the Law of Demeter); measured, 4 of 6 SOLID answers named none. "Explain the SOLID principles." uses the
general technical format, whose "never a string of technical terms" had the model avoid the names. For the named sets
interviews ask most (SOLID, ACID, CAP, the four pillars of OOP) the prompt now carries the parts by name and says to say each
one, in order; other sets are told to name their parts. Live: SOLID 8 of 8 named in order, OOP and ACID every part.
Mac: same if Mac builds its own technical prompts.

## Extra points under personal answers stay on the person (2026-12-01, Windows)

After "Why are you looking for a change?" the MORE TO SAY lines were "approach to handling high-volume Kafka streams" and
"lessons learned from scaling PostgreSQL under load"; after "What are your expectations from this role?" "approaches to
handling data consistency". The leaving, career goal and personal outlook formats now say the MORE TO SAY lines stay on
the question: what the person could add about themselves (what they want in their next team, what shaped this view),
never a technical topic. Live: "desire for deeper product ownership", "what I value in a team culture". Technical answers
keep technical extra points. Mac: same if Mac builds these formats.

## Stories never guess anyone's gender (2026-12-01, Windows)

Story answers measured on two personas: length is fine (89 to 109 words against 90 to 120), but with a teacher's resume
the invented student was "he" 7 times and the colleague "She"; the candidate retells the story about a real person whose
gender nothing here gives. The story format now says to call others "my colleague", "the student", "my manager", "the
client" or "they", never "he" or "she", unless the facts say who they are (the rule the feedback and describe-you formats
already had). Live: 4 of 4 with none, 98 to 108 words. Mac: same if Mac builds its own story prompt.

## A teacher's pass percentage, philosophy and students (2026-12-01, Windows)

A maths teacher's resume, 12 questions on the live model; answers fit the work (CBSE, board exams, parents). Three were
technical definitions and are now routed by what they ask: "What is the pass percentage of your students?" (and other
"the X rate of your Y" figures) is the person's own figure with a gap; "What is your teaching philosophy?" (any "your X
philosophy") is about the person, no tools; handling a student, learner, pupil or patient is a work habit question.
Live: gaps, 58 to 76 words. Mac: same routing if Mac classifies questions itself.

## A recruiter's ratios, negotiations and difficult hires (2026-12-01, Windows)

An HR recruiter's resume, 12 questions on the live model; the answers fit the job (Naukri, LinkedIn, changing
requirements). Fixed: "What is your offer to joining ratio?" claimed "a solid conversion" nobody gave, so hiring ratios and
rates (offer to joining, closure, selection, attrition, retention) are now the person's own figures with a gap; "How do you
negotiate salary with a candidate?" was the candidate's own pay question and is now about how they work (the person's own
salary is still pay); "Tell me about a difficult hire you closed" was general and invented the role's requirements, and a
difficult hire, candidate, client, customer, deal, case or student now asks for a story; handling a candidate who declines
an offer is a work habit question. Live: all clean. Mac: same routing if Mac classifies questions itself.

## A routing test of 157 common phrasings (2026-12-01, Windows, tests only)

Tonight's sweeps are now one test (tests/CleanerTests/RoutingSweepTests.cs): 157 common interview phrasings, English and
Hinglish, each with the kind of answer it must get (notice, pay, own figures, personal outlook, work habits, stories,
definitions, coding, system failures). All pass. Mac: the list is a ready set of expectations if Mac classifies questions.

## Tonight's rules narrowed: system failures, Git conflicts, take-home message (2026-12-01, Windows)

A sweep of 25 technical questions sharing words with tonight's rules found over-reach. "the variable part of a URL path"
and "the take-home message of the CAP theorem" were pay questions (round 59's words); "How do you handle failures in
microservices?" and "How do you deal with conflicts in Git?" got the work habit format, whose "name no tools" (round 57)
left out circuit breakers and git merge on the live model. Pay words now need pay around them ("variable part of your
CTC", "your take home"), and a failure, conflict or change in a system (microservices, Git, a database, a service, a
deployment) is a technical question unless a person is named. Live: circuit breakers, back-off, merge and rebase are back;
"conflict with a teammate" is still about the person. Mac: same if Mac took tonight's routing.

## Dream job, passions, success, expectations are about the person (2026-12-01, Windows)

A sweep of 38 common English HR questions found 9 misrouted; 6 were technical definitions. Live: "What is your dream job?"
listed PostgreSQL, Redis and AWS; "What are you passionate about?" Java, Spring Boot, Kafka and EKS; "How do you measure
success?" answered with system latency and error rates. Passions, dream or ideal job, measuring or defining success and
expectations from the role are now general questions with a format about the person that names no tools; "What is your
greatest strength?" (one) joins the strengths questions; "the most difficult decision you have made" is a story. Live: 51
to 62 words, no tools. Mac: same routing if Mac classifies questions itself.

## Under pressure, in a team, biggest achievement, what you know about us (2026-12-01, Windows)

A sweep of 30 common Hinglish questions found 6 misrouted, and comparing with English found one more. Live model:
"How do you work under pressure?" (English) was technical and answered "I rely on our existing Spring Boot services and
Kafka streams"; "Pressure mein kaise kaam karte ho?" was technical and put Java and Spring Boot in; "Aapki sabse badi
achievement kya hai?" was a technical description, not a story; "Aapko hamari company ke baare mein kya pata hai?" made
up facts about the interviewer's company (the English question leaves "[one thing you know about the company]"); "How do
you work in a team?" said "I use Kafka topics to share events ... so we see each other's work". Now: working under
pressure, in a team, independently or remotely is a question about how the person works, with no tools named; "sabse
badi / mushkil / acchi" read as biggest / hardest / best; the Hinglish company question gets the English format. Live: all
clean. Mac: same routing if Mac classifies questions itself.

## Definitions open with their article (2026-12-01, Windows)

16 of 16 live definitions opened without "A" or "The" ("Load balancer is a component", "Deadlock is a situation", "Primary
key is a column"), which reads robotic: the format quotes the bare term as the opening. The article the interviewer used
("What is a load balancer?", "Explain the CAP theorem") is now carried into that opening ("A load balancer is", "The CAP
theorem is"); names like Kafka are unchanged. Live: 10 of 10. A question asked without one ("What is load balancer?")
still opens without one. Mac: same if Mac builds its own definition prompt.

## Explaining to non-technical people is about how you work (2026-12-01, Windows)

"How do you explain technical concepts to non technical people?" and "How do you communicate with non-technical
stakeholders?" were technical definitions, and 2 of 4 live answers ended "I use it in my current work", the definition
format's tie to the job, about nothing. Explaining, communicating or presenting to non-technical people, business users,
stakeholders, clients, management or leadership is now a question about how the person works. "How do you explain the
CAP theorem?" stays technical. Live: 5 of 5 natural, 77 to 91 words. A data analyst persona (SQL, Excel, Power BI, DAX)
was otherwise accurate. Mac: same routing if Mac classifies questions itself.

## Between jobs: no notice period, last pay instead of current (2026-12-01, Windows)

A career switcher (mechanical engineer 2017 to 2021, career break, full stack course 2023 to 2024) was told "My notice
period is [your notice period]" and "My current CTC is [your number]". The fresher rule now also covers anyone whose facts
show every job ended before this year with none running to the present: no notice period ("[your joining date]"), and no
current CTC, the last one left as "[your number]". Facts with no dates are unchanged. Live: 6 of 6 right. Mac: same rule if
Mac builds its own prompts.

## A candidate's own scores, and angry customers (2026-12-01, Windows)

A customer support executive's resume, 12 questions on the live model. "What is your CSAT score?" was a technical
definition and said "My CSAT has consistently been above the target ... around [your number]", a claim the resume never
makes; "What is your AHT / KPI / NPS / quality score / typing speed / target achievement?" were technical too, and so was
"How do you handle an angry customer?". A candidate's own figure is now a general question whose format gives it only if
the facts state it, otherwise "[your number]", and never says above, below or on target unless the facts do; an angry,
irate, upset or shouting customer is a question about how the person works. "What is CSAT?" is still explained. Live:
gaps and no target claims; 81 to 82 word customer answers. Mac: same routing if Mac classifies questions itself.

## Freshers: no notice period and no current pay (2026-12-01, Windows)

With a fresher's resume facts (graduated 2025, a two month internship), the live model said "My notice period is [your
notice period]" for "What is your notice period?" and "When can you join?", and "[your number]" for "What is your current
CTC?": gaps for things someone with no job does not have. When the facts say fresher, recent graduate, entry level or no
work experience, and no job runs to the present, and nothing is set in the profile: there is no notice period (start
date left as "[your joining date]") and no current CTC (an internship stipend only if the facts give its figure). Live:
8 of 8 right; people in a job keep the old gaps. Mac: same rule if Mac builds its own prompts.

## Notice period and pay parts asked as yes or no (2026-12-01, Windows)

A sweep of 52 common phrasings found 9 misrouted. The harmful ones, live: "Is your notice period negotiable?" answered "Yes,
my notice period is negotiable" 2 of 2 and "Are you serving notice?" "Yes, I am currently serving notice", facts nobody
gave, because anything starting "Is your" or "Are you" became yes or no before the notice rules; "What is your last
working day?" and "What is your fixed and variable?" were technical (one run tied the bonus to "key delivery targets").
Notice questions (period, serving, buy out, last working day, relieving date) now get the start date format, and pay
parts (fixed and variable, take home, in hand, breakup, negotiable) the pay format; the parts of today's pay count as
current pay. Live: gaps every time, and "Serving notice" from the profile is used. "Did you notice ..." is untouched.
Mac: same routing if Mac classifies questions itself.

## Follow-ups never invent how a manager or client reacted (2026-12-01, Windows)

After a story answer, "How did your manager react?" invented the reaction 3 of 3 on the live model ("My manager was
surprised ... and asked us to add idempotent handling right away"), "How did the client take it?" 2 of 2 ("initially
concerned ... satisfied"), and "What did your manager say?" quoted a remark: as follow-ups they got the "cite your earlier
answer" format, which came before the feedback gap rule. Now, when the earlier answer and the facts do not say how that
person reacted, the answer starts with the gap "[how they reacted]" (exactly, the candidate fills it in) and then one line
on what the candidate did next, from the earlier answer. A reaction the story gives is still told. Live: 9 of 9 clean.
Mac: same rule if Mac builds its own prompts.

## Hinglish offers and "kaise handle karte ho"; no tools in work habit answers (2026-12-01, Windows)

"Kya aapke paas koi aur offer hai?" was a general question and once answered "Nahi, mere paas abhi koi aur offer nahi
hai", a fact nobody gave; it is now the other offers question and leaves "[your other offers]" (2 of 2 live). "Tight
deadlines ko kaise handle karte ho?" and similar now read as "How do you handle tight deadlines?". And 6 of 6 deadline
answers, English and Hinglish, named the resume's tools in ways that make no sense ("rely on PostgreSQL and Redis for fast
data access"); a question about the person's own way of working (pressure, deadlines, priorities, feedback, a manager or
teammate, mistakes) now says to name no tools. Live: 7 of 7 with none, 68 to 80 words; production incident answers keep
theirs. Mac: same rule if Mac builds its own prompts.

## Introductions no longer invent an earlier job (2026-12-01, Windows)

With one job in the resume facts, 4 of 4 live introductions still added an earlier one ("Earlier I started as a backend
developer", "Before that I spent my career building Java services"). The introduction format now checks whether the facts
name an earlier job (words like "previously", or two date ranges such as "2018 - 2021" and "2021 - Present"). With none,
the second part is what the person enjoys in the work or wants to take on next, and "before that" and "earlier" are
ruled out; with one, the earlier job may be mentioned as given. Live: 8 of 8 clean with one job, the earlier employer named
with two. Mac: same rule if Mac builds its own introduction prompt.

## Hinglish "why leaving" and story questions, and current plus expected pay (2026-12-01, Windows)

45 real questions on the live model. Three fixes: "Current company kyun chhodna chahte ho?" and "Job kyun change karna
hai?" were "why this role" (94 words); they are now the leaving question with its short positive format. "Ek challenging
project ke baare mein batao" became "Tell me about ek challenging project", a general question; "ek" and "koi" now read
as "a", so it is a story. The format rules for general questions now read a Hinglish question by its English, so its
format matches the English one. "What is your current CTC and expected?" said the expected pay was "in a similar range"
to today's; asked together, the answer now leaves a gap for each ("[your number]", "[your expected number]") and never
says the same or similar. Mac: same three rules if Mac builds its own prompts.

## Windows 10: every window and menu checked, right-click menu fixed (2026-12-01, Windows)

A window check opened every window and menu in the Windows 10 drawing and photographed each as a screen share sees it,
with Windows 10's rule simulated on Windows 11 (a see-through window cannot be hidden). Main window, compact bar, both
menus, saved resumes, credits, Settings and its drop-down, story bank, message box, update window and the screen area
picker were all hidden. One leak: the right-click menu WPF gives every text box (Cut, Copy, Paste) is always a see-through
window, so on Windows 10 it would have shown. Now, like tooltips, it does not open on Windows 10 while stealth is on
(copy and paste still work from the keyboard). The message box now prepares itself for Windows 10 when it is made, so no
caller can skip it. Developer builds only: REPLYSIS_TEST_REFUSE_HIDING=layered simulates Windows 10, and
REPLYSIS_TEST_WINDOW_TOUR=<folder> walks every window and menu for a capture script. Mac: check whether a right-click
menu over a hidden Replysis window shows in a screen share (macOS draws menus in their own windows); if it does, the
same rule applies: no right-click menu while hidden.

## Maya: new face, fills the window, stays on the call (2026-10-27, website + phone embed)

Live Maya is now "blazer Maya" (Simli legacy face 5894f072-8143-49f1-9cc4-e514dcaa9345, SIMLI_FACE_FIT=cover). All of it is
server side and in the website's useMayaLive / /maya-embed, so any app that shows Maya through the website or /maya-embed
gets it with no app change: the face, filling the window (fit=cover in the session reply), no 2 minute idle hang up, and
rejoining by itself if the call drops. Her lines must wait for her face (the website waits up to 30 s; the phone app's
whenReady does the same). Her replies are natural: a short real answer ("My name is Pawan") gets a human reply, never
"didn't catch that". Mac: if Mac has its own Maya screen, use /maya-embed like the phone app, and wait for status "ready"
before sending her first line.

## Free answers used: no numbers, button says Upgrade now (2026-10-27, Windows)

Owner: plan numbers read as a small limit, so customer text never shows answer or interview counts for paid plans,
and never says unlimited. When the free answers (or the free trial) run out, the message says Pro gives "a whole month
of answers, enough for many interviews", and its button reads "Upgrade now" and opens replysis.com/pricing.
Pressing for an answer with the free answers used also shows that banner once, so there is always a direct
Upgrade now button (the answer box itself says "Upgrade now at replysis.com/pricing"). Mac: same words, same button, same page.

## Finish waits for the answer being written (2026-10-25, Windows)

A customer pressed Finish mid-answer and was told "Answer still finishing, choose Finish again" (problem report, 1.0.51).
Finish now shows Saving, waits up to 30 s for the answer to complete, then finishes. Mac: same if Mac refuses Finish mid-answer.

## The phone shows the interviewer only (2026-10-25, Windows)

CompanionLink sends the transcript to the phone only while the engine's live ">>> SOURCE" is not "candidate"; on
"candidate" it sends empty. Microphone words (the candidate, or a TV in the room) never appear on the phone. Mac: same.

## Room voices kept out of the interviewer's question (2026-10-25, Windows engine)

The engine mixes microphone and computer sound into one stream, so a TV in the room (Telugu, turned into random English
words) sat inside the interviewer's question and the question never ended, so Auto never answered. duck_mic_for_call
turns the microphone down to 10% while the computer plays sound and for 1.5 s after (that quiet ends the turn), unless
the microphone peaks at 9000 or more (a close voice). Measured with a Telugu TV clip under an English question: before,
no end of turn at all; after, the question ends cleanly. Mac: same, wherever the Mac mixes the two sources.

## Phone only answers by itself; the phone's Answer button (2026-10-25, Windows + server)

Hiding for phone only now switches to Auto, because nobody can press Space on a hidden window and the owner expects
answers on the phone, not only the words heard. The phone's Answer button sends command "answer" through
/api/v1/companion/command; the laptop runs it as a Space press from source "PHONE" (not blocked by typing elsewhere).
Mac: same two things.

## The phone sees what the laptop hears, and can stop it (2026-10-25, Windows + server)

CompanionLink.cs reports to POST /api/v1/companion/laptop {listening, heard}: the transcript words as they change (at
most about 3 a second) while a phone has the Companion tab open, else only "listening or not" every 15 s with no words.
The reply carries {phones, command}; command "stop" (from the phone's Stop button, POST /api/v1/companion/command) runs
Finish once any answer being written is done. Server keeps only the latest value in memory. Mac: same reporter, hooked
where the transcript is set and where listening starts and stops, and Finish on "stop".

## Answers on the phone only, and the phone Companion screen (2026-10-24, Windows + server)

The new phone app has a Companion tab: the server copies each answer, as it streams from /interview/ask and
/analyze-screen, to the same account's phone (backend CompanionHub, GET /api/v1/companion/stream). No desktop change is
needed for that, so it already works with the Mac app too. New on Windows: Settings "Answers on my phone only" (config
PhoneOnly). When on, Start hides every Replysis window on the laptop while listening and answering carry on; Ctrl+Alt+H
hides or shows it at any time and Ctrl+Alt+R also brings it back. Mac: same setting and a global shortcut to hide and
show (no Dock or menu bar icon while hidden, matching stealth).

## No hiding warning popup: a quiet "Screen share" row in setup instead (2026-10-23, Windows)

Owner: "no need to warn, show in the setup whether it is visible or stealth". The warning popup scared new customers
off before they pressed Start (3 of 4 new Windows users on 2026-10-23, at least partly false). Setup now has a
"Screen share" row: Checking, Hidden (green), Black box or Visible (amber, with "share one window or a tab" and an
"Update the Intel graphics driver" link), or Off when stealth is off. Filled from the self-test plus the main window's
actual capture setting. Reports to admin are unchanged. Mac: same row if the Mac shows a hiding warning popup.

## Hiding refusals name the window, and only an answer window warns the customer (2026-10-23, Windows)

Three Windows 10 computers (none on 11) refused hiding with error 8, and the report could not say which window: the
guard hides every window, dropdowns and tooltips too, and any refusal warned the customer. Now each refusal report names
the window (kind, layered or not, size; at most 3 a run), only the main or answer window being refused warns
("stealth-refused"), others report as "stealth-refused-minor". The self-test line now records the main window's actual
capture setting. Mac: worth the same split if the Mac warns on any window.

## Hiding refused: the warning names the graphics maker and links its driver page (2026-10-23, Windows)

A new user's Intel HD 520 plus AMD laptop refused hiding (err 8, black box refused too). The warning now says which
driver to update (Intel first on a two-chip laptop, then AMD, NVIDIA, else Windows optional updates), the button opens
that maker's driver page, and it says to restart Replysis after. Mac: only if the Mac has an equivalent refusal path.

## Bug sweep, batch 2 (2026-10-22, Windows)

(1) The engine says who is speaking while they speak (">>> SOURCE" on Flux updates, when it changes), not only at the
turn's end: Auto can answer before the end and used the previous turn's label. (2) The badge shows answers, not
"N min left", for a paid plan with answers left. (3) No auto-add of paid minutes for a paid plan with answers left.
(4) Google sign-in waits 5 minutes, not 2, and says "not finished in the browser".

## False alarms hunted down (2026-10-22, Windows)

Same class as the room-hum watchdog: noise taken for a problem. (1) A stalled voice upload pauses screenshots sent
ahead (they filled a slow line and made the voice stall). (2) "Connection keeps dropping" needs 3 drops in 4 minutes,
not 2. (3) "Nothing heard yet" after 90 s, not 45 (a normal wait for the interviewer). (4) Auto's hold for "speech in
flight" counts only voice level (1500, not 600) and only when the candidate is the one asking: a fan delayed every
answer by up to 1 s. (5) The stealth self-test square moved to the top left, away from Windows notifications.

## Speech watchdog: voice level only (2026-10-22, Windows)

The "unanswered speech" watchdog counted any chunk peaking above 500; a customer's room hum (peaks 400 to 630) made a
healthy Deepgram connection look dead and showed "Your connection keeps dropping". Now peaks above 2000 only.

## Problem reports carry the signed-in email (2026-10-22, Windows)

client-error payload has "user" (UserSession.Email); the server stores it and admin shows it. Mac: send the same field.

## When Windows refuses every sound device (2026-10-22, Windows, tester's Cirrus Logic laptop)

Native mic 0x80070651, native speakers 0x8889000F (AUDCLNT_E_ENDPOINT_CREATE_FAILED), PortAudio -9999 / -9996:
Windows' audio service was stuck. Fixes: (1) the engine paces at real time when no stream is open (it produced
230,000 silent chunks in 3 minutes and stalled the upload); (2) "Windows is blocking the microphone" only when a
privacy switch really says Deny (registry ConsentStore\microphone), otherwise "Windows sound is not responding,
restart the computer"; (3) the app retries opening the devices every 15 s, 3 times.

## Fixes from the pre-release review (2026-10-22, Windows 1.0.48)

1. NativeAudioFeed: closing the old device waited for its capture thread while holding the lock the thread needed in
OnData; a device change mid-interview could freeze audio. Detach under the lock, close outside it.
2. RemoteAppConfig no longer delays engine start; failures are remembered for 5 minutes.
3. Every problem report starts with "STEALTH: on" or "STEALTH: OFF in Settings": the owner's own copy had stealth off
and nothing showed it. Mac: include the same field.

## Warn at start when this computer cannot hide Replysis (2026-10-22, Windows)

Proven, not trusted: StealthSelfTest shows a 16 px magenta square with hiding applied 4 s after start, copies that corner
the way a screen share does (BitBlt), and compares with the corner once the square is gone: Visible, BlackBox or Hidden.
Read the display scale only after the square is shown (175% read as 100% before). tests/StealthCheck proves it tells
Visible (hiding off) from Hidden (hiding on). Mac: CGWindowListCreateImage of a probe window does the same.

Checked at every start, before any interview: if Windows refuses full hiding (or is older than 10 2004, build 19041,
which silently only blacks the window out), a persistent notice says "Screen sharing warning": share only the meeting
window or a browser tab, with "Get the driver" (Windows optional updates). Mac: warn the same way if sharingType
.none is not honoured.

## Not a mic: Stereo Mix; nothing heard is reported; black box when hiding is refused (2026-10-22, Windows 1.0.47)

1. A desktop with no mic had Stereo Mix enabled; Windows made it the default input and Replysis listened to it.
Inputs that record the computer's sound (stereo mix, what u hear, wave out, cable output, voicemeeter out) are never
used as the mic, in the app (NativeAudioFeed.IsNotAMic) and the engine (_NOT_A_MIC); "Microphone found" counts real mics.
2. "Nothing heard for 45 s of listening" now tells the user and reports with the engine lines (it only ran in the old
Interview mode).
3. When WDA_EXCLUDEFROMCAPTURE is refused (err 8 on a Windows 10 desktop), WDA_MONITOR is applied so a capture shows
a black box, and the first refusal is reported with the graphics driver name. Mac: sharingType .none has no fallback,
but report when it is not honoured.

## Update notice shows the moment an update is found (2026-10-22, Windows 1.0.46)

The notice waited for the whole download (21 s on a good line, minutes on a slow one), so people opened the app and
saw nothing. UpdateService.UpdateFound fires before the download: "Replysis X is on its way", replaced by "ready /
Restart and update" when staged. Still never while listening. Mac: same with Sparkle's found/downloaded callbacks.

## One listening mode: no Interview or Practice (2026-10-22, Windows 1.0.45)

Always the mic and the computer's sound. The engine records per-100 ms levels of each and prints
">>> SOURCE interviewer|candidate|unknown" before each turn end: any computer sound in the turn = interviewer (covers
no-headphones echo), mic only = candidate. Auto answers the interviewer; the candidate only when no interviewer was
heard in 10 minutes (practising alone). The mode menu rows, the setup "Audio source" row, Ctrl+Shift+P and the mode tips
are gone; the pill shows Auto or Manual. Mac: same rule, the Mac already has separate mic and system streams.

## Speech connection: no false "dead" during silence; never drop the unanswered question (2026-10-22, Windows 1.0.44)

1. The watchdog called the Deepgram connection dead when nothing came back for 2 s, even while only silence was going
out; the service can stay quiet then. It now counts only from the first SPEECH chunk (level > 500) sent with no reply
since. A two minute test went from 6 reconnects to 1.
2. After a dead connection the unanswered audio is put back at the front of the buffer, but drop_stale then dropped
"the oldest" first, which was exactly that audio: a question asked across a pause got no answer. Put back audio is now
kept and the stale audio behind it is dropped. Mac: check the same two places if it has a reconnect buffer.

## Update checks never use the GitHub API (2026-10-22, Windows 1.0.43)

A customer on 1.0.40 never saw an update: both checks asked api.github.com, which allows 60 requests an hour per
internet address, and Indian connections share one address among thousands. The check now reads the release feed file
at github.com/drBindu/replysis-windows/releases/latest/download/releases.win.json (a plain redirect, no limit), and
Velopack uses SimpleWebSource on the same URL. Mac: make sure Sparkle's appcast is a plain file URL, never an API call.

## Invite a friend in the account menu (2026-10-21, Windows, next release)

A row under "How it works": "Invite a friend / You both get 5 free answers". It GETs https://replysis.com/api/referral with
the Firebase ID token, copies the link, and shows a notice with "Share on WhatsApp" (wa.me/?text=...). The reward is paid
by the website when the friend signs up. Mac: same row, same call.

## Sound straight from Windows, no device search (2026-10-21, Windows 1.0.42)

The engine used to find the mic and speakers itself through PortAudio, walking a device list that differs on every
laptop; a customer's speakers failed -9996 on every entry. The app now captures with WASAPI (NAudio) on the Windows
default mic and speakers, follows a default change within 2 s, reopens a device that stops, and hands 16 kHz mono
s16le to the engine through named pipes (REPLYSIS_MIC_PIPE / REPLYSIS_SYS_PIPE, environment variables, so older engines
ignore them). A source that cannot open falls back to the old capture. https://replysis.com/app-config.json
{"windows":{"nativeAudio":false}} turns it off for everyone without an update. Mac already does this for system audio
(the FIFO); the mic could follow the same pattern.

## Updates are announced in the top bar notice, never a window, never during an interview (2026-10-21, Windows)

No update window at launch any more (the Store launch gate is off). Every channel, the Store included, shows the
top bar notice: Store copies ask StoreContext quietly while open (asking never closes the app) and the button opens
the Store page. The check runs 12 s after opening and then every 10 minutes (was 30). A found update waits while
listening and shows as soon as listening stops. Mac: same rules for the Sparkle notice: in app banner, not a dialog,
held during a live session.

## Opacity: every copy moves to 30% once more (2026-10-21, Windows)

The first move only touched copies on the old 25%, so the owner's copy stayed on 50% after updating.
OpacityDefaultVersion 3 sets 30% (0.646) for every existing copy once; after that the user's choice is kept.

## Every window and popup is hidden from capture, not only the main ones (2026-10-21, Windows)

Popups (the mode menu, the Compact menu), tooltips, context menus, message boxes and the update window are separate
top-level windows; only windows that called SetStealthMode were excluded, so the mode menu could show in a screen share.
WindowStealth.StartGlobalGuard hooks EVENT_OBJECT_SHOW for this process and excludes every top-level window the moment it
shows, plus a once-a-second sweep (EnumWindows) as a safety net, while stealth is on. Mac: make sure every NSWindow and
NSPanel, menus and popovers included, gets sharingType = .none.

## Bought minutes must let a question through (2026-10-21, Windows, after a paying customer was blocked)

A customer bought 45 interview minutes (Rs 165) and the app kept saying "You have 0 answers left": the ask gate looked
only at credits. The gate now also lets the question go while minutesBalance > 0 (the server charges minutes, not
answers, for live answers and screen reads). The server meanwhile reports credits as at least 50 to apps while minutes
remain (real number in creditsReal), so already installed apps work. Mac: check the same gate.

## Problem reports say why, and the microphone tries every entry (2026-10-21, Windows 1.0.41)

From a real laptop's log (Cirrus Logic audio, VB-Cable installed, 2026-10-21), three more fixes in the same 1.0.41:

3. Mic error -9999 ("Unanticipated host error") on every entry means Windows' privacy switch is off. The app now says
   "Windows is blocking the microphone" with an "Allow microphone" button (ms-settings:privacy-microphone), not
   "another app may be holding it". Mac: the matching case is the macOS microphone permission; say so the same way.
4. System audio: a speaker loopback that fails (-9996 Invalid device) is retried once, then every other real speaker,
   each at its own channel count, then stereo, then mono. VB-Cable is used only when Windows' default output IS the cable,
   and only its "CABLE Output" recording side, never a "[Loopback]" entry. Before, any VB-Cable got picked and the
   session listened to an empty cable.
5. Deepgram Flux returned INTERNAL_SERVER_ERROR every ~12 s on that laptop. Two such errors within 90 s now switch the
   session to nova-3 (v1/listen) from the next connection on. Mac: same rule if it uses Flux.


A Windows laptop (Insider build 26300) reported "microphone could not be opened" and "can not hear this computer's
sound" together, and the reason (Windows' own error text) stayed in its local log. Two changes:

1. Every problem report now carries the engine's last 40 technical lines (devices found, Windows' error messages) in a
   new `detail` field; admin Live panel shows them under "What the app saw". Allowlist only: lines starting with `>>>`
   that mention MIC, SYSTEM AUDIO, WASAPI, loopback, FATAL, WARNING, failed, error, device, MODE, Deepgram, connection;
   never a line with "words were", DEBUG, FINAL, PARTIAL, segment or said, so nothing a person said leaves the computer.
   Backend `/api/v1/diagnostics/client-error` accepts `detail` (6000 chars). Mac: send the same field from its reporter.
2. Engine: when the default microphone fails at 16 kHz and at its native rate, it now tries every other input entry
   Windows lists (each audio system lists the same mic again), real devices first, the sound mapper last, never a
   loopback entry; prints "MIC stream opened OK on another entry". Mac: try every input device the same way.

## Dialogs: the real logo and calmer design (2026-10-19, Windows)

Every Replysis popup message (close confirmation and the rest) now shows the logo and "Replysis" in plain case instead
of "REPLYSIS" in green capitals, with softer spacing, a shadow and clearer buttons. Mac: match.

## Compact bar has the same mode pill (2026-10-19, Windows, owner chose it)

The slim Compact bar now carries the same pill as the top bar ("Interview" or "Practice", "Auto" or "Manual"), and it
opens the same menu; in Compact the window choice is "Full window". The bar never takes focus, so its menu stays open
until a choice, a click outside, the pill again, or Esc. Mac: same in its compact overlay.

## The top bar is decided and locked (2026-10-19, Windows): minimal

The owner tried it and chose it, and asked that it not change again. Top bar: logo, mic with its state, ONE pill
("Interview" or "Practice", then "Auto" or "Manual", with a chevron), Screen, timer, the round initials avatar,
minimise, close. The pill opens a menu: What Replysis hears (Interview: the call on this computer / Practice: your
voice), How it answers (Auto / Manual), Window (Compact / Pin on top). Shortcuts: Ctrl+Shift+P Interview/Practice,
Ctrl+Shift+A Auto/Manual, Ctrl+Shift+C Compact; F7/F8/F9 unchanged. Mac: match this layout.

## Every problem a person hits is reported to admin (2026-10-19, Windows, after 1.0.39)

Only crashes reached admin, so a tester with no microphone never showed up. Windows now sends every problem through
the same client-error report (no account, no paths; each kind once per run, up to 40 kinds), with the situation
appended ([Interview or Practice, Auto or Manual, setup or in interview]): every listening problem kind, every in app
alert except update offers, every failed answer, the speech engine stopping or giving up, screen reading failures,
a new session failing, problem notices ("could not", "nothing heard", "no microphone"...), and failed update
downloads. They show in admin, Live, Problems filter, as "Problem.<kind>". Mac: send the same.

## Header fits the window; profile is just the avatar (2026-10-19, Windows)

At the app's width the header overflowed and the Screen button covered "Practice". Now the profile in the header is
only the round initials avatar (the name is inside the menu it opens), and if space still runs short the header drops
the "Replysis AI" title first, then the words on Screen and Compact (icons and tooltips stay), and takes them back when
there is room. Mac: check the toolbar at the smallest window width in Interview and Practice with the timer showing.

## No microphone in Practice: a message that stays (2026-10-19, Windows 1.0.40)

On 1.0.39 the India tester's desktop (no microphone at all) was detected correctly, but Practice only flashed a header
note, so she kept speaking to a computer that could not hear her. Now Practice with no microphone shows an alert that
stays ("No microphone on this computer. Plug in earphones with a mic and Replysis starts listening by itself", button
"Use Interview instead"), and the app checks Windows every 3 seconds for a newly plugged microphone and restarts
listening on it. Mac: if microphone permission is denied or no input exists, say it in a message that stays, and
recover by itself when it is fixed.

## A computer with no microphone (2026-10-18, Windows, after 1.0.38)

A tester in India used a desktop with no microphone. Windows listed only the speaker loopback as an input, the
engine used it as the "microphone", and Practice listened to a silent speaker for minutes with nothing on screen
saying why.

Windows now:
- never treats a speaker loopback as a microphone (stored device, Windows default, or fallback);
- with no microphone in Interview mode, keeps listening to the computer's sound and says so once;
- with no microphone in Practice mode, shows "No microphone found on this computer. Plug in earphones with a mic
  and Replysis starts listening by itself", re-checks every 3 seconds, and starts on its own when one appears
  (engine lines NO_MICROPHONE, NO_MICROPHONE_WAITING, MICROPHONE CONNECTED).

Also (same day): every hearing problem the engine could detect but the user never saw is now an on screen message
with a one click fix: every microphone silent (muted or blocked: "Allow microphone" opens the Windows page),
the computer's sound unavailable or the call playing on a phone ("Restart audio"), the microphone could not be opened
("Restart audio"). Headphones or Bluetooth connected after the app opened: the audio restarts by itself and follows
them. "Press Ctrl+Alt+F12 for details" is gone from every user message.

Mac: check the same three cases. A Mac always has a built in mic, but an external display with a disabled mic or a
denied microphone permission is the same experience: say it on screen, and recover by itself when it is fixed.

## Deep audit of the whole Windows app: what was found and fixed (2026-10-06, Windows 1.0.30)

Owner: "do a deep audit, find more bugs, so many users will use this, no crashes, no stopping." Every file was read. What mattered, and what to
check on the Mac (items 1, 2, 7 and 9 are shared product behaviour, the rest are Windows-specific):
1. **A failed balance refresh wiped the balance.** One dropped connection replaced "1,358 answers" with the bare word "Answers" until the next
   refresh five minutes later, which reads as "where are my answers". Now the last known balance stays; the neutral word shows only before any
   balance has ever been shown. **Check the Mac badge does the same.**
2. **A fake balance at launch.** The balance label shipped with a design-time "70" and " left", shown on the Setup page until the first reply
   (or forever offline). Now neutral. Also "NO CREDITS" on the mic pill is "NO ANSWERS" and the signed-out badge says "Answers": customers only
   ever see answers.
3. **The profile photo could freeze the whole window.** It was loaded straight from Google's address on the window's own thread, so a slow or
   captive network showed "Not responding" at launch. Now fetched in the background with a 10 s limit; the initials stand in meanwhile.
4. **Restarting the speech engine froze the window for up to 6 s** (waiting for the old engine to end its session). Now done in the background
   and still finished before the new engine starts.
   **Two engines at launch (found by a live run, present for a long time).** On a launch where the speech key had to be fetched (the first
   start of the day, a new computer) the 3-second engine check and the launch's own start both waited for the same key, both saw it arrive in
   the same millisecond, and both launched an engine: two processes 6 ms apart, one forgotten by the app, so it kept listening, kept a speech
   connection open and kept writing the transcript file until the computer was restarted. Now one start at a time (a gate), the newest request
   wins, and a close during a start stops the engine it was starting. Measured after: one engine at start and one after a restart, window never
   stalled more than 85 ms. **Check the Mac: can its engine be started from two places, and is the one it forgets ever stopped?**
5. **"Already running" for a copy that was closing.** Closing and reopening right away (a restart to fix something) hit the single-copy lock held
   by the copy still saving. The new copy now waits up to 8 s for it.
6. **The log file had no size cap.** It grew without limit in a long session (one measured session reached 1.6 GB earlier). Capped at 20 MB, then
   set aside as the "previous" log.
7. **Google sign-in took the first connection as the answer.** Browsers open spare connections and ask for an icon; a silent spare made sign-in
   time out and an icon request made it fail. It now keeps listening and ignores anything that is not this attempt's answer (tested over real
   sockets). **If the Mac uses a loopback redirect, check it does the same.**
8. **The global keyboard hook had no safety net**; an exception there ends the whole process. It now passes the key on and logs.
9. **A screen answer could die on a stream line with no "choices"** ("the given key was not present"), after being charged; and a server error
   sent as an object could surface as a .NET type message. Both now parse safely (screen path and spoken path).
10. **"Cannot reach the speech service ... a work or school network or a VPN" appeared the instant a long-running session dropped, and
    never went away.** The wait for a connection was counted from when the engine process STARTED, so in a session older than 25 seconds any
    drop (or an engine that exited) was already "stalled" at the moment it happened; and the banner was persistent with nothing to take it
    down, so it sat above a transcript that was working. Seen live: engine killed at 01:08:11, back online 1.4 s later, banner on screen
    anyway. Now the wait is counted from when the connection went away, and a banner that explains a speech problem comes down by itself the
    moment nothing is wrong any more. **Check the Mac for both: what the "stalled" clock is measured from, and whether its problem notices
    clear themselves.**
11. **Slow-link protection that does not cost a question.** The screenshot sent ahead of a question (Screen live) is 300 to 500 KB; on a
    hotspot that uploads 20 to 50 KB a second it was still going when the first question was asked and the answer waited behind it (measured:
    9.8 s to the first word, with the server having answered in half a second; the provider answers in 100 to 300 ms). The governor only
    learned the line was slow by losing a whole picture. Now a 160 KB throw-away test upload (64 KB is not enough: a mobile line lets the first 64 KB through in a burst, 192 KB/s measured, then settles at 66 KB/s) (to the same endpoint, no image in the body, so the
    server answers 400 and keeps nothing) runs at launch and whenever the line is in doubt, and pictures go ahead only after it came back within
    1.2 s; a failed picture makes the next step a small test, not another picture. A changed network resets it. Same recorded questions, this
    PC: six answers averaged 1.4 to 1.7 s (worst 2.0 s) against 6.1 s (worst 11.1 s) in the bad run. A mobile line that allows a burst can
    still pass the test and time out on a full picture, which costs a second on a question now and then, no more.
12. **The "Auto is on..." hint was drawn like an answer** (14 pt semibold). Now 12 pt regular and dimmer, so an empty screen is not mistaken for
    an answer that arrived.
13. **Answers ended by handing the conversation back** ("Let me know if you'd like more detail", "Would you like me to go deeper?", "Does that
    make sense?", or a question put to the interviewer such as "What does your team use?"). Owner: "it is asking a reverse question".
    Nothing in the prompt said to stop on the last point. Now both: a rule in the prompt (never end with a question or an offer to say more;
    the only time to ask is when the interviewer invites questions) and a net under it (`AnswerClosers`): the last sentence is dropped when it
    STARTS like a hand-back, or is a question and the interviewer did not just invite questions (`IsCandidateQuestionInvitation`). Narrow on
    purpose: "If you want fast lookups, use a hash map." stays, the only sentence of an answer stays, code is never touched, and the bullets
    under MORE TO SAY lose only a trailing offer. Applied while streaming too, so a closer is never shown and then removed. **The Mac
    prompt and answer cleaning need the same rule and filter.**
14. **A question with a long pause in the middle was answered as two questions.** "Can you tell me how you would monitor a service ... [2 s]
    ... and what alerts you would set up?": the second half opens with "and what", which `AsksItsOwnQuestion` takes for a new question
    (that rule exists so "And what is Python?" is not glued onto "What is Java?"). The grammar separates them: a new question puts the verb
    before its subject ("what alerts WOULD YOU set up?"), only a clause inside a sentence puts the subject first ("what alerts YOU WOULD set
    up"). Now the second kind is joined and the whole question re-answered once (live, 2.2 s and 1.0 s pauses: `Continuation 1/2 heard`).
    The first half is still answered first, because it is complete and waiting for a tail that may never come would slow every question,
    so a joined question still costs two answers. **Check the Mac's tail rule for the same embedded-clause case.**
15. **Weak uplink: screen questions.** Measured on the hotspot this app is used on: 66 KB/s sustained, so a 480 KB screenshot (640 KB packaged)
    is ten seconds before the model starts. On a line that has failed the upload test or lost a picture, captures are now kept under 200 KB
    (palette 128, 64, 32 colours, then scaled down, never below legible: the real 255 KB capture of a busy screen came out at 178 KB). The
    normal 700 KB budget returns as soon as the line proves itself again.
16. **Screen answers now look exactly like spoken answers, and no longer stack.** Before: every screen read was put on top of the previous
    ones under a "SCREEN 3:41 PM" banner, with only the newest answer's code in the code panel (older answers lost their code), and the
    prose was shown raw while it streamed (fences and headings visible, then jumping into place at the end). Now: the answer box is
    cleared, one quiet line says what was read ("From your screen: LeetCode, Two Sum"), and the answer is in the same shape as any other:
    the part to say, the code in its own panel, the complexity under it. The text is cleaned while it streams with the same pipeline the
    finished answer gets (`ScreenAnalyzer.PostProcess` then the closer filter), so nothing jumps. The finished answer goes into the
    answer history (`_answers.Append`, `JumpToNewest`), so Ctrl+Alt+Left / Right reach older screen answers like any other. A screen answer
    keeps `allowClosingQuestion: true` for the closer filter (a candidate may end a design answer with a clarifying question).
17. **The complexity bar took the wrong line.** Any line containing `O(...)` went to the small bar under the code, including the spoken
    sentence itself ("I'll use a hash map; this gives O(n) time and O(n) space"), so the one thing to say was missing from the answer box.
    A complexity line now has to START with Time, Space, Runtime, Complexity, Overall or Total (or with `O(` itself), and the bar joins up
    to two of them ("Time O(n)   Space O(1)"; before, only the first). Found live on the screen test. `ComplexityOf` is unit tested.
18. **"NEED" on a problem that runs past the bottom of the screen.** The model replies with one sentence and a line `NEED` plus what is
    missing; the heading was stripped and a stray "The constraints section." was left under it. It now reads "Still need to see: The
    constraints section." (`RewriteNeedHeading`, shared by the streaming and the finished text).
19. **A dialog in front of the problem was captured instead of the problem.** "Save changes?", an error box or a sign-in prompt belongs to
    a window behind it, and that window is what the question is about. The foreground window is now resolved to its root owner
    (`GetAncestor(GA_ROOTOWNER)`) and that frame is captured, with the dialog on top of it. Our own windows and minimised owners are
    skipped. **Check what the Mac does when a sheet or alert is frontmost: use the parent window.**
20. **Copy code failed silently** when another program (clipboard manager, remote desktop client) held the clipboard: the button logged it
    and the candidate pasted old text into the editor. Copying now retries for about a second (`Clipboard.SetDataObject(text, true)`) and
    the button says "Copy failed, try again" if it still could not.
21. **The "pick an area" overlay did not cover the whole desktop** when a second monitor had different scaling (150% next to 100%): the
    window came out the wrong size and part of the screen could not be selected. It is now placed in real pixels over the whole virtual
    screen once it exists (`SetWindowPos` with the `SM_*VIRTUALSCREEN` metrics).
22. **Screen questions answered in about a second on any line (server, deployed 2026-10-06; works for 1.0.29 and the Mac too).**
    The screen read (stage one) used to start when the question arrived. It now starts when the picture reaches `/screen-cache`, so
    the question waits only for the answer model: warm, a question reaches its first word in 0.2 to 0.45 s (it was 2 to 4 s). The
    coding answer also streams its spoken part (SAY THIS) as it is written and holds back only the code, because the signature
    correction needs the whole code. Nothing to change in the Mac app to get this, as long as it already sends the picture ahead.
    The backend logs `[SCREEN_TIME]` lines for the read, the charge and the first words.
23. **A line too slow for pictures sends the screen's WORDS instead (Windows 1.0.30; the server side already accepts it).**
    `/screen-cache` takes `{"text": "..."}` instead of `{"image": ...}`, and `/analyze-screen` takes `imageIds` that point at it (or an
    inline `screenText`). 3 KB instead of 150 to 500 KB: measured on a hotspot that carries 66 KB/s, first word 0.94 s against 7.8 s
    (light picture) and 18.7 s (normal picture). Windows reads the words with `Windows.Media.Ocr` at 1.5x size, lays them out by panel
    (`ScreenOcrLayout`: the page is cut at empty vertical gutters and each panel is read down on its own, indentation kept), and
    uses it only when the line has not passed the upload test (`LineCarriesPictures`). A fast line keeps sending the picture. **The
    Mac can do the same with the Vision framework (`VNRecognizeTextRequest`), which is more accurate on code than the Windows
    reader (it loses digits in small monospace type and symbols such as ^ and ->).** The server tells the models to repair
    reading noise silently and never say that anything was misread.
24. **The glass look is back.** Commit 509eb42 had swept a parallel restyle into the repo (translucent white-alpha glass replaced by
    near-opaque slate). Restored in ca77b35: App.xaml brushes, the Credits, Settings, Sessions and Update windows, the main window's
    colours and the sessions list's code-built colours. The sizes, layout and the new segmented switches were kept; the switch now
    uses white-alpha too. Nothing for the Mac, but if either app is restyled again, check translucency first.
25. **Ready the moment the computer wakes (Windows 1.0.30).** A speech connection that was open when the lid closed is dead after it,
    and the engine only finds that out by timing out (about 20 s) and then backing off, so the first question after opening the lid met a
    deaf app. `SystemEvents.PowerModeChanged` with `PowerModes.Resume` now restarts the engine 2.5 s after waking (the network adapter
    needs a moment). **The Mac equivalent is `NSWorkspace.didWakeNotification`.**
26. **Never asleep, even when nobody is using it (server deployed 2026-10-07, Windows 1.0.31).**
    Server (nothing to do on the Mac): every 30 s the backend makes one tiny real request to the answer model, the screen model, the
    database (as a transaction, which is what a charge is), the website, and every 60 s a throwaway token from each speech provider
    through the speech controller's own connections. So no connection goes cold, and `GET /api/v1/health/ready` says whether each part is
    awake, slow or down. Both speech tokens are now requested at once when listening starts (they were one after the other).
    Windows: `AlwaysReady` opts the app and its speech engine out of Windows' efficiency mode (`SetProcessInformation` with
    `ProcessPowerThrottling`, execution speed and timer resolution), and holds the computer awake only while an interview session runs
    (`SetThreadExecutionState`, released when it ends). **The Mac equivalent: `ProcessInfo.beginActivity(options: [.userInitiated,
    .idleSystemSleepDisabled], reason:)` for the session, and `.latencyCritical` so App Nap never slows it.**
27. **"Hello. What's up?" was answered with a lecture about the Unix "up" command.** "What's up", "what is up", "wassup", "what's new",
    "what's going on", "how are things", "good to see you" and similar are small talk now, answered with the short canned line and never sent
    to the model, with the curly apostrophe a speech recogniser may write handled too. A real question after it (anything not filler) is
    still a question. **Check the Mac's small talk list for the same gap.**
28. **Say which app you are (server deployed 2026-10-08, Windows 1.0.31).** The admin page now shows whether each person has the Windows app,
    the Mac app or the website open, and which version. The server reads two headers on every request to OUR server only (never GitHub,
    Google or anyone else): `X-App-Platform: mac` and `X-App-Version: 1.0.247` (the plain version, digits and dots). Accepted platform values
    are `windows` and `mac`; anything else is ignored, and they are labels only (nothing is granted, charged or limited from them). On Windows
    this is a `DelegatingHandler` (`AppIdentityHandler`) that adds them only when the request host equals our backend host. **On the Mac add
    the same to the shared HttpClient for our backend calls.** Until a Mac build sends them, a Mac user shows as "App, older version".
29. **Tell the server you are open, once a minute (server deployed 2026-10-08, Windows 1.0.31).** Found the same day by the owner: he had the admin
    page open in Chrome and had closed the Mac app, and the panel still showed "Mac 1.0.248, open". The website tab and the apps all write the same
    `lastActive` field, which says somebody is here but not where, so a closed app was kept looking live by an open tab. Each surface now also
    pings the server: `POST https://replysis.com/api/v1/presence` with `Authorization: Bearer <the Firebase ID token>` and the same two headers as
    item 28 (`X-App-Platform: mac`, `X-App-Version: <version>`). No body, answer is `204`. **On the Mac send it every 60 seconds while the app is
    open and signed in, next to the existing presence write**, fire and forget, never blocking and never shown as an error (a failure just means
    the next ping tries again). The server writes `lastAppAt` and the panel shows the Mac only while that is under 2.5 minutes old, so a closed
    or crashed app drops off by itself without any "I am leaving" message. Do not send it for a signed-out person (it answers `401`). It does not
    touch credits and nothing is decided from it. Windows is `PresenceTracker.BuildPingRequest`, with a test.
    **Two more, added the same night after the owner closed the Mac app and the panel still showed it open, with nothing under listening.**
    (a) When the app quits, send `DELETE https://replysis.com/api/v1/presence` with the same headers and token (wait at most about 1.5 s for it,
    never block the quit on it). The server then marks that app closed and the admin page drops it at once; a crash or a closed laptop sends
    nothing and ages out after two minutes instead. (b) When a session starts or stops, send the ping straight away with `?listening=1` while a
    session is running and without it otherwise, and keep that flag on the once a minute ping. This is what makes "Listening" show the moment
    it starts; the once a minute audio report only stamps it after a full minute of audio. Windows is `PresenceTracker.SetListening` and
    `PresenceTracker.Leave`, called from the session start, end and close points in MainWindow.
30. **A screen with nothing to answer (found 2026-10-09 by the owner).** He pressed Screen live with a chat window in front and the screen
    answer was "WHAT THIS IS / DO THIS: Ignore this informational screen ... / I am ready for the next prompt or interview question", all in
    the heavy answer weight. Nobody can say that aloud, and the prompt had caused it: it said every answer ends with a SAY THIS line "whatever
    is on the screen", so the model invented one. The prompt now has a NOTHING ASKED shape for a screen with no question, problem, task, error or
    decision (two lines: `NOTHING ASKED`, then one plain line saying what is on the screen; no SAY THIS), and the display turns that into
    "No question on this screen. It shows: <line>. Press F8 when a question or code is showing." Windows is `ScreenAnalyzer.RewriteNothingAsked`
    plus the new paragraph in the screen prompt, with tests. **Mirror both on the Mac: the prompt paragraph and the rewrite.**
31. **The speech engine file is shared, and its read helper was crashing the engine on silence (fixed 2026-10-09).** `_read_stream_timeout` in
    `speechmatics_engine.py` gave up on a read after 0.2 s and immediately started another on the same audio stream. A silent WASAPI loopback
    blocks for as long as nothing plays, so reads piled up on one stream and Windows' audio library killed the engine every 1 to 3 minutes (an
    access violation in AUDIOSES.DLL, or heap corruption in ntdll), hidden by the app restarting it. Now one read is in flight per stream, and a
    read that has not come back is waited for again, so no audio is lost. **Pull the file, rebuild the Mac engine, and run a 15 minute silent
    session** (a quiet room, nothing playing) checking that the engine process keeps the same id. The Mac may never have hit it, since it
    captures differently, but it is the same helper. Test: `tests/engine/test_read_helper.py`.
32. **A question asked while the speech connection stalls must not be lost (found 2026-10-10 in the real installed Windows app).** The first
    spoken question of a test got no transcript at all: the speech provider closed the connection (1011, "did not receive audio data within the
    timeout window"), and the audio that was recorded but not yet sent died with the connection (a new empty buffer started), plus nothing was
    captured during the reconnect wait. Fixed in the shared `speechmatics_engine.py`: (a) one `BufferedMixedStream` for the whole Deepgram run,
    kept across reconnects, `KEEP_ON_RECONNECT` 15 to 100 chunks (10 s); (b) audio from before a capture gap longer than 3 s (sleep, long stall) is
    cleared, never replayed; (c) `_send_with_stall_guard`: a send that does not complete in 3 s puts the chunk back and raises `SendStalled`, so the
    reconnect happens in 3 s instead of waiting 10 s for the provider to give up. **Pull the file, rebuild the Mac engine, run both tests in
    `tests/engine/` and one real spoken question across a Wi-Fi switch.** Nothing else in the Mac app has to change.
33. **The compact bar must show the state it is opened in (found 2026-10-10 in the real installed Windows app).** Opening Compact in the middle of
    a listening session showed "Ready, Ctrl+Alt+Space to listen" while Auto was listening and answering, because the bar starts from its
    default and is only told the mic state when it next changes. A person who pressed the shortcut it suggested turned listening off. Windows
    now calls its mic-state update right after opening the bar (`CameraMode_Click`, next to the Screen live sync that was already there).
    **Check the Mac's compact view for the same: open it while listening and confirm it says so at once.**
34. **Auto must not answer half a question, and must not answer the candidate (2026-10-11, Windows 1.0.33; made with Codex, tested on the
    real build).** (a) A recogniser that punctuates a pause turns "What is" into "What is?" and Auto answered it. `IsBareQuestionOpener`
    holds those exact openers ("what is/are/do", "why/how do you", "can you") but never a finished "What is Java?" (a real test answered
    that one in 306 ms). (b) An unpunctuated question waits 650 ms after the provider's utterance end, 850 ms after its speech-final, and
    1.2 s when it said nothing (it used to be a flat 1.2 s), more after a late continuation this interview (`AmbiguousWaitMs`). (c) With the
    microphone mixed in (Practice), only an explicit extension is merged into the previous question, and a boundary only counts as a
    question when it addresses the candidate ("your experience with...", "you mentioned..."): a candidate's own sentence must not become a
    paid second answer. (d) Opening-fragment pauses are not learned as the speaker's pace (`CanLearnPaceFrom`). (e) A bounded hold of at
    most one extra second while microphone audio is in flight (`HoldForInFlightMicAudio`, fed by `RecentMicActivityEvidence`). (f) Canned
    replies (greeting, small talk, closing) are logged as local, not as a model request. **Check the Mac's Auto for the same six cases; the
    rules live in `AutoTurnRules.cs` with tests in `tests/CleanerTests/AutoQuestionTests.cs`.**
35. **Shared engine changes in `speechmatics_engine.py` (2026-10-11, Windows 1.0.33): pull the file.** (a) `mix_audio` no longer picks the
    louder source every 100 ms (that removed syllables of the quieter speaker); it keeps both, pads the shorter packet, and mixes at 0.65
    each; an all-zero source returns the other untouched. (b) The muted mic drain reads the same native-duration packet as the live read
    (a pending read survives an unmute; 1600 frames on a 48 kHz mic returned 33 ms as the first 100 ms). (c) Deepgram key terms: the
    candidate's own terms (first 50) go before the built-in list and the whole list is held to 480 bytes, because the provider's ceiling is
    500 tokens and counting terms alone could not enforce it. (d) Deepgram `no_delay=true`, so a spoken number or date is not held for up
    to three seconds by Smart Format. (e) The transcript file is written before the "received" line is printed, so a reader that reacts to
    the line never reads the previous text. Tests: `tests/engine/test_streaming_options.py`, `tests/test_audio_samples.py`. **Pull the
    file, rebuild the Mac engine, and check one Practice session where the speakers and the microphone are both live (item (a) is the
    one that could echo on speakers).**
36. **Windows only: the "close while working" dialog** says "Close Replysis?" with Keep running as the default and a red Close app button.
    Nothing to port unless the Mac asks the same question on quit.

37. **An update download must not hang forever (found 2026-10-10 on the real installed Windows app, fixed 2026-10-12, Windows 1.0.34).** The
    update to 1.0.32 sat on "Downloading..." for good with the package complete except its last 460 bytes: the connection dropped without
    closing and the downloader has no read timeout. `UpdateDownloadGuard` watches the download's progress, cancels an attempt that has not
    moved for 2 minutes, retries up to 3 times, and then reports a failure so the next launch checks again. **Check the Mac: does the
    Sparkle download have a stall timeout, and what does the person see if it never finishes?** Test: `tests/CleanerTests/UpdateDownloadGuardTests.cs`.
38. **Speech must be ready within seconds of launch, not twenty (found 2026-10-12 in a real log from another Windows laptop).** The first
    Deepgram connection after the app opened timed out after 8 s, then a network probe of up to 8 s ran before the retry, so nothing was
    listening for about 20 s (`[DEEPGRAM] error: timed out during opening handshake` at +8 s, `Connecting...` again at +19 s, online 0.8 s
    later). In the shared `speechmatics_engine.py`: the first attempt is given `_DEEPGRAM_OPEN_SECONDS` (4 s, +2 s per failure) and a first
    timeout is retried at once with no probe; the probe only runs after a second failure. **Pull the file, rebuild the Mac engine, and check
    a cold start on a slow network: the line `STATUS: ONLINE` should come within about 5 s of `Connecting...`.** Test: `tests/test_engine_contract.py`.
39. **A screen read that finds nothing to answer is no longer charged (server, deployed 2026-10-12; applies to every app).** The screen prompt
    makes the model open with `NOTHING ASKED` when the screen holds no question (the empty desktop, "Program Manager"). That read took 5 s
    and cost an answer. `InterviewController` now sees the marker while streaming and refunds. **Check the Mac sends the same prompt and
    marker; if its prompt differs the refund never triggers.**
40. **The speech dictionary was empty for every returning person (found 2026-10-12 in a real log).** The engine reads the custom dictionary
    (`vocab.txt`: names, tools, companies from the resume) once, when it starts, and deletes the file. At launch the engine started about
    1.4 s BEFORE the saved resume was put back in the box, so the file was written with nothing and the whole session ran without the
    person's own words (`[VOCAB] No terms written` then `Restored last resume`). Windows now builds the dictionary from the saved resume on
    disk until the startup restore has happened (`VocabResume.Choose`), and respects an empty box afterwards. **Check the Mac: does its
    engine start before the saved resume is restored, and is the dictionary written from the restored text?** Test:
    `tests/CleanerTests/VocabResumeTests.cs`.
41. **Weak connection: the voice goes up in half the bytes (2026-10-13).** The speech audio alone is 32 KB/s up the line, which is most of a
    phone hotspot's upload, so anything else going up (a picture, an answer request) made the words late. Deepgram accepts 16 kHz **mu-law**
    (`encoding=mulaw&sample_rate=16000`) with the same words and half the bytes (15.6 against 31.2 KB/s, measured live, the same recorded
    questions). In the shared `speechmatics_engine.py`: `_deepgram_url(slow_line)`, `_pcm16_to_mulaw` (a G.711 table), `_slow_line_requested()`
    (reads `slowline.flag` in the app data folder, ignored once it is 15 minutes old), and `_send_with_stall_guard(..., encode=...)` which
    converts only what goes up the line, so a chunk put back after a stall is still 16 bit. The app writes the flag from its own upload tests
    (`SetWeakLineFlag` in `MainWindow.xaml.cs`: set when a test upload or a picture send is slow or fails, deleted when one passes) and the
    engine looks at it each time it connects. A good line never uses it. **Check the Mac: does it have an upload test, and does it write the
    same `slowline.flag` into the folder the engine reads? Without the flag the engine behaves exactly as before.** Tests:
    `tests/engine/test_weak_line_audio.py`, `tests/test_engine_contract.py`.
42. **A bad line no longer demotes a session to the slower recogniser, and a dead connection is noticed in four seconds (2026-10-13, found in
    a real log, 05:32).** The connection to Deepgram died silently after a picture upload; the engine only noticed when the send buffers
    filled, 14 s later, the retry timed out, and "2 failed connections in a row; Speechmatics takes over" put the person on the slower
    recogniser for the rest of the session (late words, "empty results" lines). In the shared `speechmatics_engine.py`:
    (a) a watchdog raises `DeadConnection` when audio has been going out for 4 s and nothing at all has come back (Deepgram answers about
    once a second even through silence); (b) a line problem (stall, silence, reset, handshake timeout, ping timeout) is retried on
    Deepgram: the first at once, then once the host answers a TCP connect (polled every 0.5 s), and Speechmatics takes over only after 8 in a
    row once Deepgram has answered from this machine, or 3 when it never has; (c) audio sent into the dead connection and never answered is put
    back for the next one; (d) the smaller voice format (item 41) is used for 15 minutes after any line problem; (e) pings every 5 s with a 6 s
    allowance, so a connection that died while muted is replaced before the person speaks; (f) in the first 6 s after audio starts flowing
    again the first message must arrive within 2.5 s or the connection is replaced and the audio re-sent (Wi-Fi that drops flows every half minute
    kills the idle connection, and the first question after a wait found it dead). NEW SETTING `REPLYSIS_DEEPGRAM_ONLY=1` in the environment, or the flag `--deepgram-only` (the Windows app sets the
    environment variable; it first passed the flag and an older engine rejected it with a usage error, so speech never connected, 2026-10-14;
    the engine now also ignores arguments it does not know, with a line saying so): Deepgram is the only recogniser for English, a failing connection is retried forever and never handed to Speechmatics, and 401/402/
    403/429 print the same `Refused with N` line and wait. The Mac does not pass it, so its behaviour is unchanged until you decide.
    **Decide for the Mac whether to pass `--deepgram-only`; the owner wants Deepgram only.** Tests: `tests/engine/test_line_resilience.py`
    (drives the real loop against a local server that answers, goes quiet, or never answers), `tests/test_engine_contract.py`.
43. **The answer connection is checked while listening, and a quick reconnect is not announced (2026-10-13).** Two app side changes that
    belong beside item 42. (a) The backend only speaks HTTP/1.1, so a pooled connection that a home router dropped silently is found out by
    the next real question writing into it. `WarmBackendAsync` (a HEAD to `/api/v1/resume/status` on the answer client) now runs every 8 s
    while the microphone is open and once at every unmute, with its 6 s allowance unchanged (a shorter one was tried and taken back: cancelling a slow but
    working connection on a lossy line makes the next question pay for a new one). It still runs every 25 s when idle. (b) `SpeechHealth.IsJustABlip`: no "problem" notice, and no
    red state, for the first 1.5 s after the speech connection drops, because the engine replaces a dead connection in about a quarter of a
    second and the warning was flashing for that long several times a minute. **Check the Mac has an equivalent keep-alive and does not flash
    its connection warning for sub-second reconnects.** Tests: `tests/CleanerTests/SpeechHealthTests.cs`.
44. **A question cut off on "And" takes the rest of the sentence with it (2026-10-14, the owner's Practice test).** The interviewer said
    "Tell me what is Java and also tell me about your experience. And ... what work you've done before". Auto sent the first part ending on
    "And" (the words for "And" landed 1 ms after the decision), and in mixed microphone mode the rest was answered as a separate question,
    because there a continuation had to begin with "and/also/...". Now (a) `AutoTurnRules.EndsOnConnector`: if the question that was sent ends
    on a joining word (and, or, but, also, plus, then, with, because, like), what follows merges into it in any mode; (b)
    `HoldForInFlightMicAudio` holds a submission while microphone speech from the last 900 ms (was 450) has not produced words yet, because
    the words for a sound arrive 0.5 to 1 s after it. **Check the Mac's turn rules for both.** Tests: `tests/CleanerTests/InstantResponseTests.cs`.
45. **A finished question that trails off on "And" is answered at once, and what follows is merged into it (2026-10-14).** "You know what
    language is your preferred? And" waited 4.5 s (an Unfinished ending: up to 4 s for the rest, then the flush), and the follow-up "Tell me about
    that language" was answered as a new question because it asks something by itself. Now `ClassifyTurnEnding` returns Finished when the text
    before a trailing and/or/but/plus ends with "?" or "." (four words or more), and `LooksLikeContinuation` accepts anything up to 20 words that
    starts within 8 s of a question sent on a joining word AND points back at it (`AutoTurnRules.RefersBack`: that, this, it, those...), so the
    answer is redone for the merged question; a new topic ("what work have you done before") still gets its own answer (owner). The quick
    confirmation after Deepgram's speech_final is now 250 ms (was 450; owner wants 0.3 s), 650 ms after a tail has been merged. **Check the Mac's turn rules.**
46. **A follow-up about the question just answered updates that answer, whatever it starts with (2026-10-14, owner).** "Give me an example of
    that", "Why did you choose it?", "Tell me more about that project", "Can you elaborate?" within 20 s of a question merge into it and the
    answer is redone (`AutoTurnRules.IsFollowUpOnPrevious`, checked first in `LooksLikeContinuation`). A tail that opens with "and" but then asks
    something new ("And what work have you done before?") is now its own question unless it points back (that/it/this). **Check the Mac.**
47. **English on Windows now uses Deepgram Flux (2026-10-14).** Measured on the same recorded questions: nova-3 sends the words while someone
    speaks exactly once a second however the audio is sliced (12 runs); Flux sends them every 0.24 s, first words at 0.5 s instead of 1.0, the
    same words (better on "PostgreSQL"; "Redis" needs the keyterm, which Flux accepts), mu-law works, and it calls the end of a turn itself. In
    the shared engine: `REPLYSIS_DEEPGRAM_MODEL=flux` (environment, set by the Windows app) switches `_deepgram_url` to `wss://api.deepgram.com/v2/listen`
    with `model=flux-general-en`, `eager_eot_threshold=0.5` and the same keyterms. Its `TurnInfo` events become the usual lines: Update and
    StartOfTurn print PARTIAL, EagerEndOfTurn prints FINAL + SPEECH FINAL (about 0.4 s before the sure call, so Auto answers as fast as on nova-3),
    TurnResumed undoes the early call, EndOfTurn commits the turn and prints FINAL + UTTERANCE END. **Flux rejects `{"type":"KeepAlive"}` with
    UNPARSABLE_CLIENT_MESSAGE and closes the connection**, so the engine never sends it in Flux mode; with pings alone Flux stayed open through
    3 minutes of no audio. Flux sends a message at least every 0.3 s even in silence, so the dead-connection watchdog (item 42) works unchanged.
    Without the variable the engine is nova-3 exactly as before (the Mac). **Decide for the Mac; check Flux pricing against nova-3.**
    Tests: `tests/test_engine_contract.py`, the engine loop run against real Flux in both voice formats.

48. **Pressing to answer waits 300 ms, not 100 ms, for the last words when no end of speech has been called (2026-10-16).** A real
    log (owner's PC, Practice mode) showed the question sent with 78 of its 98 characters and shown that way on screen: after the press
    the app waited for the transcript to be unchanged for 100 ms (5 reads of 20 ms), but Flux updates the words only every 240 ms and runs
    about half a second behind the voice, so 100 ms is the gap between two updates, not the end of the words. The answer was built from the
    cut question and the on screen line stayed cut. `AutoTurnRules.FlushStableChecks(false, false)` is now 15 (300 ms); with a speech final
    already latest it is still one read, so the normal interview path is not slower. Any port that polls for a stable transcript after the
    key press needs the stable window to be longer than the provider's update interval. Test: `InstantResponseTests`.

49. **The engine says how far behind the speech service is, and the answer key waits for the last words (2026-10-16).** Same evening,
    the cut went on after item 48: "design a URL" was the last word, and 5.1 s of voice had never been answered when the key was pressed.
    Flux sends `audio_window_end` (seconds of audio it has listened to) on every TurnInfo. The engine now counts the seconds of voice it
    sent on the connection and writes `speech_lag.txt` = `<seconds behind> <unix time>` on every message, BEFORE the pause check.
    After the key press the app keeps waiting while `AutoTurnRules.SpeechServiceBehind` says behind (over 0.6 s, or no message for 0.7 s
    during this listening), at most 1.5 s more. Measured on real Flux: median 0.6 s behind, worst 2.7 s, about 0.1 s right after the voice
    ends. No file (an older engine, nova-3) means no change. The Mac needs the same two halves if it uses Flux.

50. **The screenshot sent ahead steps aside for the live voice (2026-10-16, owner chose "pace the upload").** On the owner's PC a
    590 to 651 KB picture sent ahead when listening started held the line for 8 to 15 s, and Flux answered nothing in that time, so
    questions went out half or empty. Same sentence, same engine, no upload: every word. `PacedContent` sends the picture in 16 KB
    pieces, at most 64 KB/s while listening, and before each piece waits while the speech service is behind (item 49) or has not
    answered once a second into listening (`AutoTurnRules.UnansweredSinceListening`). Capture is unchanged. The item 49 wait is now
    judged as of the key press, skipped once the end of speech is called, and capped by the clock (a 20 ms delay is ~31 ms on
    Windows; a loop count cap let one answer wait 4.4 s). Tests: `PacedUploadTests`, `InstantResponseTests`.

51. **A muted Flux connection is replaced every 15 s (2026-10-16).** Measured against the real service: fresh connection, the test
    question whole 5/5; after 30 to 45 s with no audio, cut 3/3 (about half the messages), once a keepalive ping timeout; 8 to 15 s,
    whole. While pause.flag is set the engine closes the connection after `_FLUX_QUIET_REFRESH_SECONDS` (15) without audio and opens
    a new one at once, printing no OFFLINE and counting no failure. Test: `test_a_muted_flux_connection_is_replaced_before_it_goes_stale`.

52. **Flux: a sentence's end is its early call or its confirmation; a silent Flux line is dead after 2 s (2026-10-16).** Flux sends
    EagerEndOfTurn (FINAL + SPEECH FINAL) and then EndOfTurn (FINAL + UTTERANCE END). Judged on SPEECH FINAL alone the confirming FINAL
    looked like words after the end, and every key press waited 300 ms for nothing; `SpeechEndTicks()` now takes the later of SPEECH
    FINAL and UTTERANCE END (measured: wait 453 ms -> 24 ms, first word 0.42 s). `_FLUX_SILENT_SECONDS` = 2.0 (nova-3 stays 4.0):
    Flux answers every 0.24 s, so a stall is found and the unanswered audio replayed before the key press. No false reconnect in
    8 healthy runs against the real service.
53. **New users start at 30% opacity, main window and Compact alike (2026-10-16, owner).** Stored default 0.62 -> 0.646, which the
    slider shows as 30% (slider % = 1 + (stored - 0.5) / 0.5 * 99). Existing users keep what they chose. A cream restyle was tried
    the same day and dropped by the owner: the dark glass stays.
54. **Main window opens at 930 x 560, was 980 x 590 (2026-10-16, owner: a little smaller).** Minimums (880 x 540) unchanged.
55. **Existing users on the old 25% default move to 30% too (2026-10-16, owner: "u didnt make the opacity 30 by default").** Item 53 only
    reached new installs: every settings file already held 0.62. Once per settings file (`OpacityDefaultVersion`), 0.62 becomes 0.646;
    any other level is kept. Slider saves now round to 3 places, since 2 places stored 30% as 0.65 and it reopened as 31%.
56. **India gets its own screening options, chosen automatically (2026-10-16, owner: no choosing, detect the country).** The app asks
    `https://replysis.com/api/geo` (the same country the checkout uses for rupee prices) and falls back to the time zone / region.
    India: work type (full time, third party payroll contract, contract to hire, freelance, internship), NOTICE PERIOD (immediate,
    serving notice, 15 to 90 days), OTHER OFFERS, WHERE (work from office, hybrid, remote, relocation), pay hint in LPA. No visa or
    C2C lists. India answers are stored apart from the US ones (`inWorkType`, `inNotice`, `inOffers`, `inWorkLocation`, `inPay` in
    jobcontext.json); the prompt gets "Notice period:" and "Other offers:" lines instead of work authorization and can start.
57. **India pay by the minute (2026-10-16, owner).** Rs 5 a minute, bought on the website (15 to 600, slider), with auto add of
    15 minutes (owner changed it from 30). Prices: Rs 5 a minute at 15 minutes, cheaper per minute up to Rs 649 for 600, all under Pro. Server: `minutesBalance` on the user; reported listening is taken from it first; while it is above 0 answers cost
    no credits. `/api/v1/interview/credits` and `/api/v1/usage/listening` return `minutesBalance`. App: badge shows "N min left"
    while minutes remain; at 2 or fewer it POSTs `https://replysis.com/api/minutes` {"action":"add"}; if the answer has
    needsApproval + a checkout.stripe.com url, it shows a notice with "Add 15 minutes" (never opens a browser by itself).
---

## No "listening limit" wording anywhere a customer can read it (2026-10-05, Windows 1.0.30)

Owner: "we removed that completely, we only put the credits and answers." A banner and a red label next to the answers badge still said
"Monthly listening limit reached" and "fair use limit for listening". The server still keeps a hidden ceiling (Free 15, Pro 900, Max 1,800
minutes of speech a month, so an open microphone cannot cost money), but customers are told about ANSWERS only. **Now:** on the free trial
that ceiling is simply "Your free trial is over" (same way forward as running out: add answers or Pro); on a paid plan it says "You have reached
this month's limit ... renews on the first of next month ... contact support"; the red label beside the badge is gone; the badge tooltip and the
server's own 402 text say "this month's limit". A test fails if either message ever contains listening, minute, hour or fair use. **Check the Mac
for the same phrases** (and for any text it shows straight from the server's 402 body, which now says "You have reached this month's limit.").

---

## Faster again: 450 ms confirmation, 200 ms endpointing, and where the rest of the delay lives (2026-10-01, Windows 1.0.30)

Owner: "I want as much speed as instant." The server was not slower (provider first byte 108 to 290 ms all day). Measured with recorded
questions, last spoken word to first word on screen was about 1.7 s, made of: the speech service saying the speaker stopped (557 ms,
measured by streaming the same recordings straight to Deepgram with the engine's settings), Auto's own confirmation (650 ms), and the
answer starting (0.2 to 0.4 s). Changes: **endpointing 300 to 200 ms** in the engine (457 ms; 150 ms measured 388 ms but starts splitting
ordinary phrasing); **confirmation after a speech final 650 to 450 ms**, going back to 650 for the rest of the interview the first time a
tail is merged into a question already sent (`AutoTurnRules.SpeechFinalConfirmAfterTailMs`, `_tailMergesThisInterview`), because a tail
re-answers the whole question and is paid for twice. Result, same recordings: Auto's own wait 567 to 412 ms on average, total 1.34 to 1.6 s
(was 1.7 to 1.8). The Mac shares the engine file, so it takes the endpointing change with it.
**What it would take to go further:** the remaining floor is the service's 0.46 s, our 0.45 s and the answer start. Below about one second
the answer has to START while the speaker is still finishing (prepare a free, uncharged answer from the interim text and charge only when
the question is confirmed). That needs a server endpoint and careful billing, and is not built.

---

## The engine ready all day: the hourly pass was never renewed, and a new computer's first start is warmed up (2026-10-01, Windows 1.0.30)

Owner: "the engine has to be ready every time, any time, any situation", after seeing "connecting" on a brand-new PC.
1. **The hourly speech pass renewal never ran.** The pass is checked only when a connection is made, so a connection already open
   carries on past the hour. But the engine holds the pass it was started with, so the first drop after the hour (a blip, a wake) reconnects
   with an expired pass, is refused, and the app has to notice, fetch a new one and restart the engine: tens of seconds of deafness. The
   code meant to swap it early hung off the listening-meter timer AND returned at once while listening, so it could never run. Now
   (`SttRenewalRules`, own 30 s timer): with 8 minutes or less left, and nobody mid-question (no answer being produced, no words in the last
   4 s, Manual not held), it fetches a new pass and restarts the engine; in Auto it stands down, restarts, and the engine coming online re-arms
   Auto (about 1.3 s). At most one try per 10 minutes. Proven live with `REPLYSIS_STT_RENEW_WINDOW_MIN=59` (developer builds): renewed in the
   first minute, Auto re-armed, 6 of 6 questions answered afterwards. **Check the Mac: does anything swap the pass before it expires, and does
   it actually run while Auto is listening?**
2. **The engine has a `--warmup` flag** (shared file, additive): it loads everything and exits (0.76 s the first time, 0.2 s after). The app
   runs it once at launch in the background (`EngineWarmup`), so on a new computer Windows scans and caches the seventy-odd engine files while
   the person signs in or fills in Setup, not while they wait for "connecting". Older engines just reject the flag and exit, harmlessly.
   **Take the engine change on Mac too (keep the file shared) and warm it the same way.**
3. The latency test used a hard-coded audio device number that moved when the owner's audio devices changed; it now finds the virtual cable by
   name. Worth doing in any timing harness: a harness that plays into the wrong device reports "no answer" and looks like an app bug.

---

## Opened with no connection yet: the app threw people to the sign-in screen (2026-10-01, Windows 1.0.30)

Found by the offline launch scenario, and it matches a tester's photo: the sign-in window with "Welcome back" and the saved email filled in.
The id token lasts an hour. Opening the app later than that needs a refresh before the window can open, and if that refresh failed for ANY
reason, including "the Wi-Fi is not up yet" or "the hotspot is still connecting", the app showed the sign-in screen. Anyone who opens the
app within seconds of waking the laptop was asked to sign in again, every time. **Now:** Google refusing the saved sign-in (HTTP 400, 401
or 403: revoked, disabled) is the only thing that asks for a new one (`UserSession.ClassifyRefreshStatus`). No connection, a timeout, a 429
or any 5xx waits 3 s, asks once more, and then opens the app signed in with the saved sign-in; every request refreshes first and retries on
a 401, so it catches up by itself when the network returns (`ContinueOfflineWithSavedSession`). **Check the Mac for the same: a failed
silent refresh at launch must never show the sign-in screen unless the server refused the sign-in.** The wake scenarios also needed a fresh
sign-in to run at all; the developer hook now fakes one at any age (`REPLYSIS_STALE_TOKEN`), and `wake-network-late` now keeps the fake
server down for 25 s because launch itself now spends about 11 s retrying.

---

## Choosing Practice while Auto was idle never opened the microphone (2026-10-01, Windows 1.0.30)

A tester in Auto, Interview mode, clicked Practice and spoke; nothing happened, ever. Interview mode hears the meeting only. The switch
waited "until this question is over", and in Auto the app counts as "listening" at all times between questions, so with nobody asking
anything the wait never ended and the engine was never restarted with the microphone (log: `MODE: system-audio-only -- mic never
opened`, no restart after `[AUDIO] Practice: ...`). **Fixed:** the switch waits only for a question in progress (an answer being
produced, a question being flushed, someone speaking in the last 4 s, or Manual with Space held); otherwise it applies at once, standing
Auto down so the restarted engine re-arms it (`AudioSourceRules.SwitchMustWait`, `ApplyAudioSourceNow`). A deferred switch is also
checked on the listening tick, not only when an answer ends. **Check the Mac's Interview/Practice switch for the same dead end.**

---

## No popup for a survivable fault; faults are reported quietly (2026-10-01, Windows 1.0.30)

A new PC showed "Replysis recovered from an unexpected problem ... You can keep working" on every launch, as a dialog (before any
window exists the in-app banner falls back to a MessageBox). It gave the person nothing to do. **Removed:** a fault the app survives
is logged and reported, never shown. A fault the app cannot survive still says "Replysis has to close".
**New server endpoint, usable by the Mac with no server work:** `POST /api/v1/diagnostics/client-error` (no sign in, 30 a hour per
address, 8 KB) with `{version, os, source, type, message, frames}`; the server strips emails and user names in paths and writes one
`[CLIENT_ERROR]` line to its log. Windows sends the method names from the stack, never paths, accounts, answers or resumes, at most 6
a run, each fault once (`ClientErrorReporter`). **The Mac should report the same way and never show a dialog for a survivable fault.**

---

## A slow connection: the screenshot sent ahead filled it, so answers waited and speech dropped (2026-10-01, Windows 1.0.30)

Measured on the owner's phone hotspot, which uploads only 20 to 50 KB a second. Every 16 seconds Watch Screen captured a 500 KB
screenshot and uploaded it to `/interview/screen-cache`, gave up after 15 seconds (HttpClient timeout), and started the next. The
upload never finished and kept the connection full almost all the time. Results, same recorded questions, same connection:
speech connection dropped (`keepalive ping timeout`, `no audio within the timeout window`) about every minute; ask to first word
3.6 to 8.7 s instead of 0.3 to 0.8 s; one of six questions never answered; average last word to answer 22 s. The screen said
"Cannot reach the speech service ... a VPN ... try a phone hotspot" to someone already on a hotspot.
**Fix (`UplinkGovernor`):** one send ahead that fails or takes over 6 s pauses sending ahead for 60 s, doubling to a ceiling of
10 minutes; one quick send trusts the connection again. A send ahead is given up after 8 s, not 15, and is cancelled the moment a
question starts, so the question has the connection to itself. The next screen question reads the screen on demand. Same
connection after the fix: no speech drops, 6 of 6 answered, first two questions answered in 1.4 and 2.0 s.
**The Mac almost certainly has the same shape** (prepared shots on a timer). Check it on a throttled connection (`Network Link
Conditioner`, 0.3 Mbps up). Also: live audio is 16 kHz PCM, about 32 KB a second, which a 0.3 Mbps uplink cannot always carry
even with nothing else running. That needs a lower rate audio mode when sends back up; not built yet.
**Wording:** a connection that was up and keeps breaking now says so ("Your connection keeps dropping", `ListeningProblems.Kind.UnstableConnection`,
two drops within four minutes) instead of blaming a VPN. Using the same account on two devices is allowed and was not the cause;
the only thing two devices share is the account's request limit and its answers.

---

## A brand-new account was told "no credits" on its first sign-in (2026-10-01, fixed on the server, Windows 1.0.30)

Found from the owner's sister's PC: a new Google sign-in, then "no credits" and no transcription, with five answers on the badge.
**Cause (server, affects every client including Mac):** a new account's first speech key request arrives about a second after sign-in,
BEFORE the website has written the account record (`POST /api/auth/session` creates it). `getCredits` answered 0 for a missing record, so
the key request got 402 "No credits remaining". The credits request a moment later was fine (25 credits). Nobody had tested a brand-new
SIGNED-IN account; the earlier live test used a guest device.
**Fixed on the server** (`FirestoreCreditsService.getCredits`): a missing record is created on the spot with the free trial, with the same
fields the website writes; the website then only updates it, and now also fills in email and name if the backend made it first. Every
installed client benefits, Mac included, with no client change.
**Client (Windows):** a refusal for credits is now forgotten the moment the balance shows at least one answer
(`RecoveryPolicy.CreditsRefusalIsStale`, applied in `FetchAndDisplayCreditsAsync`). Before this the 1.0.28 rule "wait five minutes after a
402" made the false refusal stick, so the screen said "your free answers are used" next to "5 answers" for five minutes, and the mic did
nothing. **The Mac must not believe a credits refusal that its own balance contradicts.** Test: sign up as a brand-new Free account on a clean
machine and check the first launch hears and answers within seconds.

---

## Customers see answers, never credits; the packs moved (2026-09-29, Windows 1.0.29)

Owner: "don't expose the credits in detail". Credits stay inside the server and the code; anything a customer can read
says ANSWERS (5 credits = 1 answer everywhere). The server needs no change.

- **Wording.** The badge says "12 answers" (or "1.5k answers"), the credits window is the answers window, the
  tooltip says "About 11 answers left this month" or, for the free trial, "About 3 free answers left. Free answers do
  not refresh." No number of credits appears anywhere. `PlanFacts.BadgeText / AnswersLabel / Answers` is the pattern.
- **Rounding.** What someone HAS rounds down (12 credits is 2 answers), so it never overstates. Costs are whole answers.
- **The packs left the pricing page** (three plans and three packs side by side made Pro look like the worse deal). They
  are offered only where someone has just run out, and in the account under "Add more answers"
  (`https://replysis.com/account#add-answers`), for Free, Pro and Max alike, in rupees in India. Windows: running out
  of answers shows a "Get more answers" button that opens that page (`NextStep.MoreAnswers`); the listening limit
  still opens the plans. The account page offers Pro and the packs together.
- **Stripe.** The pack products are renamed "Replysis Quick Boost - 100 answers", "Replysis Interview Sprint - 300
  answers" and "Replysis Best Value - 1,000 answers", because that name is what Stripe's own checkout page shows.
  A pack purchase now returns to `/account?answers=added`.
- **Terms** say "Answers" where they said "Credits". Worth a lawyer's glance, since the unit changed.
- `check-sync.mjs` now fails if a customer screen says a number of credits, or "credits left/remaining", or if the packs
  come back to the pricing page. **A Mac app that still says credits fails the same test once it has a `PlanFacts`.**

---

## New plans: 5 free answers once, Pro 500 a month, Max 1,500 a month (2026-09-29, Windows 1.0.29)

Decided with the owner. The server enforces it (deploying it applies to every client, Mac included). The Mac
app must SAY the same things. Everything below is what Windows changed; `PlanFacts.cs` is the pattern.

| | Free | Pro | Max |
|---|---|---|---|
| Credits | 25, once | 2,500 a month | 7,500 a month |
| Answers (5 credits each) | 5 | 500 | 1,500 |
| About this many interviews (30 answers each) | less than one | 15 | 50 |
| Price | $0 | $34.99 (was $29.99) | $79.99 (was $49.99) |

1. **Free is a one time trial, not a monthly allowance.** It used to be 100 credits refilled every month. The server no
   longer refills Free at month end (`FirestoreCreditsService.creditsAfterReset`; the website has the same rule in
   `data/productFacts.ts`). Someone who signs up on the 30th still has all five answers on the 2nd. A guest gets the
   same five, per device. Existing free accounts keep whatever they already hold.
2. **Never describe Free as monthly on the Mac.** Windows: the credits window says "5 answers, one time" and "Not
   refreshed"; the credits tooltip says "free answers do not refresh"; the sign in screen says "5 FREE ANSWERS TO TRY IT".
3. **Running out of the free answers is the moment someone decides**, so it says what Pro is, in words, with no number
   (`ListeningProblems.Describe(NoCredits, freeTrial: true)`): "Your free answers are used. That is what Replysis does
   in a real interview. Pro gives you a whole month of answers, enough for many interviews." A paid plan that runs out
   still says its credits renew. The screen read message for a guest and a free account says the same, with Pro's
   answers and interviews taken from `PlanFacts`.
4. **Low warnings are in answers, not raw credits:** amber at two answers left or fewer (`CreditsLowThreshold = 10`),
   blocked below one answer (5).
5. **Starting a live session on the website no longer costs a credit** (it was 1, so 25 credits were not five answers
   there). It still needs enough credits for one answer to get a speech token.
6. **Listening is unchanged and still invisible:** the hidden fair use guard is Free 15, Pro 900, Max 1,800 minutes of
   speech. It is not in any customer text.
7. **Yearly plans are hidden** on the website, and the packs are unchanged (500, 1,500, 5,000 credits for $9.99,
   $24.99, $69.99). The Mac app must not offer yearly either.
8. **India:** rupee prices unchanged (Rs 699 and Rs 1,299), credits now equal the dollar plans.

Verification is `node scripts/check-sync.mjs` in the website repo: it compares the server, the website and
`PlanFacts.cs` against the agreed numbers, checks the ladder (each step bigger, dearer and no dearer per answer), that
no customer text still says the old numbers, that every reset uses the one rule, and worst case profit including India.
It was run with three numbers broken on purpose and failed each time. **A Mac `PlanFacts` equivalent would let it
check the Mac too.**

---

## Closing the lid: waking from sleep left the app dead (2026-09-29, Windows 1.0.29)

Found by leaving a running app on a laptop that slept for two hours. On waking, the network was not up
yet, and the app never recovered even after it was: the mic button said SIGN IN and the banner said
"Speech transcription is not available ... Fix your Speechmatics key in Settings". Three separate flaws,
each enough to keep it down:

1. **The speech key was requested with an expired sign-in token.** The answer path refreshed the token
   first; the key path sent whatever was stored (`FetchSpeechmaticsKeyCoreAsync`). The refresh had failed
   because there was no network, so the server answered 401 and the app called that "sign in again".
   Now the token is refreshed first, and a 401 for a signed-in person gets one forced refresh and one more
   try before it is called a sign-out. **Any client that asks for a key needs both.**
2. **No connection was not retried like one.** A request that could not be made at all waited 30 s and
   left the previous refusal on screen. Now 2, 4, 8, 15, then 30 s (`RecoveryPolicy`), and the screen
   forgets the old refusal. Nothing reached the server, so nothing counts against its limits. The
   engine-restart backoff no longer climbs while the only thing missing is the key.
3. **Rejected speech credentials were renewed once, and a second rejection marked the engine failed for
   good.** Now there is no permanent stop: 5, 15, 30 s, then every minute, for as long as the app is open
   (`RecoveryPolicy.CredentialRenewalWaitSeconds`). The old "fix your key in Settings" state remains only for
   the Sarvam languages.
4. **Engine (`speechmatics_engine.py`): no network at all is not a broken provider.** Two DNS failures in a
   row used to hand the session to the slower fallback, which failed the same way. Now a failure that
   looks like "cannot reach anything" (`_looks_like_no_network`) is checked against a real connection to
   other hosts (`_network_is_down`; a name lookup alone is not enough, Windows answers those from its
   cache while the network is down) and, if the machine is offline, waits and retries Deepgram without
   counting the failure. One host blocked while others work still falls back, as before.
5. The engine monitor now starts before the profile and credits calls at launch (it started after them,
   and they can take many seconds to fail with no network), so a laptop opened before its Wi-Fi is back
   retries the speech key at once.

Tests: `tests/scenarios` gained `wake-token-rejected` (the app believes its token is fine and the server
says 401), `wake-token-expired` and `wake-network-late` (no server for the first 12 s). The first was
run with the fix switched off and fails with the tester's exact symptom (told "sign in again", 0
refreshes), so it can fail. Developer builds take `REPLYSIS_TOKEN_URL` (loopback only) to send refreshes to
the fake server and never write fake tokens over the real saved sign-in, and `REPLYSIS_STALE_TOKEN`.
Not exercised end to end: the engine's wait-for-network branch itself (needs the real network to drop).

---

## Instant response: Auto no longer waits on top of the wait; smaller upload; words type in (2026-09-29, Windows 1.0.29)

The product is the speed. Recorded questions were played into the real app and timed, per stage.
Measured on one connection, before and after (the speech service's own delay varies by seconds from
run to run on a mobile link, so the comparison is between the parts the app controls):

| stage | before | after |
|---|---|---|
| Auto's own wait after the service said the speaker stopped | 1.1 to 2.6 s, 1.8 s average | 0.14 to 0.74 s, 0.5 s average |
| request upload (whole prompt, resume loaded) | 19 to 23 KB | 7 to 8.5 KB (gzip) |
| ask sent to first word on screen | 1.5 to 1.9 s (0.5 to 1.4 s on good runs) | 0.31 to 0.83 s |
| last word spoken to first word of the answer | 2.8 to 10 s | 1.3 to 2.2 s, 1.8 s average |

1. **Engine prints `>>> SPEECH FINAL`** when Deepgram's `speech_final` is true (after `>>> FINAL received`).
   It is Deepgram's own call that the speaker stopped (`endpointing=300`), about 1 s before
   `>>> UTTERANCE END`. A separate line, so nothing reading the old ones is affected. The Mac engine
   should print it too (`tests/test_engine_contract.py` checks it).
2. **Auto sends a plainly finished question 650 ms after SPEECH FINAL** (`AutoTurnRules.QuickSendWaitMs`),
   250 ms after UTTERANCE END, instead of the flat 1,500 ms it added on top. "Plainly finished" is unchanged:
   a question mark, or a request such as "Tell me about yourself." Statements still wait the full 2.8 s.
   A tail that arrives is merged as a continuation exactly as before.
3. **The slow-speaker floor now learns from the speaker, not the connection** (`GapWasASpeakerPause`).
   It took the longest gap between transcript updates as the speaker's pause. On a slow link the service
   sends an update about every second, so those gaps became "pauses" and questions that plainly ended waited
   1.2 to 1.6 s. Now only a gap the service heard a pause in counts: SPEECH FINAL or UTTERANCE END arrived
   inside it and the speaker then carried on. Engines without the signal (Speechmatics, Sarvam) are judged the
   old way; the app knows which from the engine's start-up line (`DEEPGRAM ENGINE: READY`).
4. **Flush is one look, not five, once SPEECH FINAL is the latest event** (`FlushStableChecks`), because
   nothing is in flight. Saves about 100 ms on every Auto question and on Space.
5. **The keep-warm request now uses the client the answers use.** It went through a second client with its
   own connection pool, so it warmed a connection no answer ever used, and the first question after a
   quiet minute opened a new one. Now HEAD every 25 s (was GET every 75 s) on the same client.
6. **Request bodies are gzip compressed** (`RequestCompression`, over 1 KB). The prompt upload was the
   slowest, most erratic part of an answer on a slow uplink: a tiny request answered in a steady 0.13 s, a
   13 KB one took 0.13 to 1.08 s over the same connection. **Server (deployed, `GzipRequestFilter`)** decodes
   `Content-Encoding: gzip` and passes everything else through untouched, so existing clients are not
   affected; decompressed size is capped at 8 MB; a body that says gzip and is not gets 400 before any
   charge. If a server ever answers 400/415/501 to a compressed request the app resends it once plain and
   stays plain for the run (safe: that refusal comes before any charge; nothing else is ever repeated). The
   Mac client can use the same server support with no server change.
7. **The transcript types in** (`TranscriptTyper`, `SetTranscript`). Words arrived in whole phrases, each
   time the service sent a new version of the sentence, which reads as lag. They now type in a character or two
   per drawn frame, never more than about a third of a second behind what was heard; a revised word is taken
   back and typed again. Everything that decides anything (Auto, what is sent) reads the real text
   (`_transcriptTarget`), never the part typed so far. Skipped when Windows animations are off.

Tests: `InstantResponseTests` (rules, typing, compression), `GzipRequestFilterTests` (server). Developer
builds with `REPLYSIS_AUTOTEST` log each typing step as `[TYPER]`.

---

## The update notice: check repeatedly, and never hide it behind an error notice (2026-09-29, Windows 1.0.29)

A tester's laptop showed no "update ready" notice for 1.0.28. Two flaws, both ours:
1. The check ran ONCE, 12 s after launch. An app left open when a release came out never looked again.
2. A rule added in 1.0.27 skipped the notice while an error notice was showing, so someone stuck on a
   problem the update fixes was never told about it.

Now: the check repeats every 30 minutes while the app is open (`UpdatePolicy.RecheckEvery`; GitHub allows
an address 60 unauthenticated requests an hour, so this leaves room for about 30 people behind one
address), a version is announced once, and the notice shows whatever else is on screen and hands the
screen back to the error notice when dismissed. The silent path is unchanged and is why updates still
arrive without a notice: the update downloads in the background, is staged, and is swapped in when the
app closes. **If the Mac has a one-shot launch check, it has the same gap.**

---

## Server: refused speech-key requests no longer spend the mint budget; scenario test (2026-09-29)

**Server (deployed, `SttController`):** the strict limits (12 keys an hour per account, 5 a minute per
address, the guest ceiling) now apply only when a token is about to be minted. A request refused with
402 used to count too, so an account refused a dozen times was locked out for an hour behind a 429 that
hid the reason. A loose limit still guards the credit lookups. `SttKeyOrderTests` proves 60 refusals in a
row stay 402, an account restored after 40 refusals starts at once, and farming is still stopped. The 402
text says "fair use limit". **Clients on any platform benefit at once, and a Mac client that retries on a
short timer after 402 is no longer punished for it.**

**Scenario test (`tests/scenarios/`):** the real app against a fake server playing each account
situation, checking what the person is told and that the app does not hammer the server, with a picture
of each screen. Developer builds accept `REPLYSIS_BACKEND_URL` (loopback only) and skip the saved speech
key when it is set. Not compiled into release builds.

---

## A rate limit reply hid "no listening time"; the app hammered the key endpoint (2026-09-29, Windows 1.0.28)

A Free tester updated to 1.0.27 and still got nothing, and now not even the explanation.
Her log: `STT_KEY Rate limited; retrying in 60 seconds`, `0 listening minutes left`.

- **Cause 1, the server allows a signed-in account 12 speech-key requests an hour**
  (`SttController.PER_IDENTITY_PER_HOUR`) and counts refused ones too (`SimpleRateLimiter`
  increments before checking). After a 402 the client retried every 30 seconds, so the twelve
  were gone in six minutes and every later answer was 429.
- **Cause 2, the app forgot why.** Problem detection looked at the latest status code, so the 429
  replaced the 402 and the screen fell back to "reconnecting", explaining nothing.
- **Fix:** a definite refusal is remembered (`SpeechmaticsOutOfListeningTime`,
  `SpeechmaticsOutOfCredits`) and beats the latest code in `ListeningProblems.Detect`. After a 402 the
  client waits five minutes, not 30 seconds. Clicking the credits badge asks again
  (`UserSession.ForceSpeechRetry`), so someone who just upgraded is not stuck. Tests in
  `ListeningProblemTests`. The Mac client, if it retries on a short timer after 402, will do the same.
- **Her allowance was already spent** under the old mic-open metering: 59 minutes recorded against
  a limit of 15, for 9 answers. Only that one account was over its limit.

---

## One meter: credits only. Listening counted as speech. Slower scrolling. (2026-09-29, Windows 1.0.27)

**Owner's decisions, in his words:** the free tier is 20 questions, 5 credits each, so
100 credits. "Credits and no minutes, no hours, nothing." "If the mic is on, no need
to calculate it; calculate by the question or the word itself." "I don't want to lose
money." Cause: a Free tester had 55 credits and 0 listening minutes and saw
"55 credits, 0m left", spoke to a silent app, and thought her laptop was broken.

**What changed (client):**
- **Nothing in the UI mentions minutes or hours.** The badge is "55 credits"; its
  tooltip says "about 11 answers left" (`ExplainCredits`, from `AnswerCreditCost = 5`,
  which must equal `INTERVIEW_QUESTION_COST` on the server). The "N min left" notices are gone.
- **Listening is metered by speech, not by how long the mic is open.**
  `ListeningBilling.CountableSeconds`: an interval counts only if a non-empty transcript
  result arrived in it or in the 6 s before (`_lastWordsReceivedUtc`). Simulated: an hour
  of Auto with 20 questions used to bill 60 minutes and now bills about 5. Tests in
  `BillingTests`. The Mac meters mic-open time today and will burn the same free allowance
  the same way; it needs the same rule.
- **The server limit stays, as a hidden fair use guard** (Free 15, Pro 900, Max 1,800 minutes
  of speech, unchanged) so an open mic cannot cost money. When reached the app says, in
  words, "You have reached this month's fair use limit for listening. You still have
  credits..." and offers plans. Worst case per plan keeps at least 61% margin (see
  `frontend/scripts/check-sync.mjs`).
- **Every reason it cannot hear is explained in words** (`ListeningProblems.cs`): no
  credits, fair use limit, sign in expired, service busy, reconnecting, no microphone, no
  speech service. A test fails if one has no explanation or states a number.
- **The provider-capacity error** ("Add available transcription capacity, then restart the
  audio service from Settings") was written for an operator. It now tells the user it is
  temporary and not their account.
- **Scrolling is under half speed everywhere** (`WheelScroll.cs`, one class handler for every
  ScrollViewer; measured 21.6 px a notch against the Windows default of 48). The Mac needs the same.

**Website (same change, deployed):** pricing and account copy say credits and answers, never
hours; "Live listening included with your credits, subject to fair use"; the web interview
page meters speech the same way; the table now says Starter includes the Windows app.

**Prevention:** `node frontend/scripts/check-sync.mjs` checks that server, website and app
agree, that customers see credits only, and that no plan can lose money. `RELEASE_CHECKLIST.md`
here lists what to run, including walking the app as a brand new Free user.

---

## "55 credits but no listening time" now explained in words (2026-09-29)

A Free-plan tester (uid BZmG...) updated to 1.0.26, spoke, and got no transcription.
Not her laptop: her debug log showed `STT_KEY 402: monthly listening time used up`.
Credits (55 left, 5 per answer) and listening time (0 left, Free = 15 min a month,
`PLAN_MONTHLY_AUDIO_MINUTES` in `FirestoreCreditsService.java`) are two separate
meters, and Auto keeps the mic open, so 15 minutes goes in one sitting. The only
sign was a small red "NO LISTENING TIME" label beside a badge reading "55 credits,
0m left". Now: a persistent banner in words ("Credits pay for answers... Listening
time pays for hearing the interview... Free includes 15 minutes a month... F8 still
works") with a **See plans** button, the same text where the answer would appear,
a badge that reads "55 credits  No listening time left" in red, and a tooltip
explaining both meters. The update banner no longer replaces it (one banner fits at
a time). The Mac should say the same in words when its listening time is used up.

**Policy question left open for the owner:** 15 free minutes disappears fast with
Auto. Options: raise Free (cost is about $0.54 per listening hour), or count only
time with speech in it.

---

## "No transcription" in Interview mode, explained on screen (2026-09-29, after 1.0.26)

A tester updated to 1.0.26, spoke for a while and saw nothing. Interview mode (the
fresh-install default) hears the meeting only and never the candidate's own voice,
by design, and nothing on screen said so. Worse, my Auto hint rewrite the night
before had dropped the sentence "Your own voice is not picked up". The hint now says
it again and points at Practice, and after 45 s of an interview with no words heard
at all, a one-time banner offers **Switch to Practice** (`_wordsHeardThisInterview`,
`ListeningMeterTick`). If the Mac has an equivalent system-audio-only default, a new
user speaking into it needs the same explanation.

---

## Update banner gets a button (2026-09-28, Windows 1.0.26)

Owner: users could not tell how to update from "Replysis 1.0.25 is ready", which
had only a close X. The banner now has **Restart and update**. It closes the app
through its normal shutdown (the usual "still working, close anyway?" question
if an interview is live, session saved, engine stopped) and the updater reopens
it on the new version (`WaitExitThenApplyUpdates(..., restart: true)`). Settings'
"Update Ready" dialog uses the same path; the old abrupt `ApplyUpdatesAndRestart`
is gone. Copies that cannot update themselves get a **Download** button instead.
Nothing restarts without a click. If the Mac shows an "update ready" notice, it
needs the same button.

Note: the button ships in 1.0.26, so the 1.0.25 -> 1.0.26 update itself still
shows the old buttonless banner. From 1.0.26 on, every update has the button.

---

## Auto, round three, and answers that are easy to say (2026-09-28, Windows 1.0.26)

Client-side only (the prompt is built in the client).

**Verified live, silently** (recorded interviewer played into a VB-Audio cable,
developer build): acknowledgement + question, split questions, context
sentences, asides ignored, a killed speech engine recovered in 3 s and Auto kept
answering, follow-up merged. All nine scenarios passed.

- **Noise glued in front of a question** ("Frame partner sequence Tell me what
  is Java.") is now cut to the question. A noisy room on an open mic produced it.
- **Space in Auto recovers a question set aside in the last 30 s** instead of
  answering only the noise that came after it.
- **"Tell me..." / "Walk me through..." commands** get the fast 1.5 s wait when
  the provider confirms the end, like "?" questions (2.9 s -> about 1.5 s).
- **Definition questions as people say them**: "Tell me what is Java", "Can you
  explain what Kafka is", "What's Docker" now reach the 4-5 sentence definition
  answer. "Tell me what is Java" had been getting a one-line textbook sentence.
  "What's" is rewritten to "What is" in the sent question.
- **Detailed now really is longer**: a firm word count (160-230, or 60-90 for
  yes/no) that says it overrides. Measured, same four questions: Short 161/157/
  38/223 words, Detailed 223/181/87/314. The soft "go further" wording measured
  no longer than Short.
- **Easy to say out loud** (owner: "the user has to speak by reading from the
  screen... pure human words"). New EASY TO SAY rule first in the voice
  section and again right above every spoken answer: short sentences, everyday
  words, terms explained plainly, no semicolons, brackets or symbols. The
  definition rule no longer asks for "real mechanism names". The client cleaner
  also turns prose semicolons into full stops and "e.g." into "for example"
  (code untouched). The Mac should apply the same prompt change; it is the same
  model and the same complaint.

---

## Auto, round two: from the owner's live test (2026-09-28, Windows 1.0.26)

Client-side only.

- **Space in Auto now means "answer what you heard, now".** Owner's request, as a
  second way to get an answer when Auto has not decided a question is finished.
  Only while listening with words on screen, never while an answer streams, at
  most once a second (Space used to cancel answers and fire tiny requests in
  Auto, which is why it was switched off). `TryAnswerNowInAuto`.
- **Faster answers for plain questions.** A question ending in "?" that the
  provider has also marked ended (UtteranceEnd after the last words) now waits
  1.5 s, not 2.8 s, floored by the speaker's own mid-question pauses. Measured
  before: 3.5 s from last word to first answer word. A tail that still arrives
  is merged as a continuation.
- **"So what is Java?" got a textbook answer.** The definition voice only
  matches questions starting "What is". The sent question now drops "So / Now /
  Okay so / Next question" in front. "And / also / but" stay (merging reads them).
- **A film playing on the computer was answered line by line** in Practice. Any
  5-word sentence counted as a prompt. Statements now count only when aimed at
  the candidate (second person, or "let's talk about", "I'd like to hear about"),
  and the same rule gates the system-audio boundary fallback, which the earlier
  timing fix would otherwise have let answer the interviewer describing their team.

---

## Auto mode audit: seven faults, most of them silent (2026-09-28, Windows 1.0.26)

Client-side only. Found by replaying realistic interviewer speech through the
shipping rules, by the owner's own 1.0.25 debug log (18:30 to 19:02), and by a
live run of a developer build. Every one of these is worth checking on the Mac.

1. **Auto died after any engine crash.** The crash-restart path set
   `isListening = false` but left `isMuted = false`. Auto starts only from muted
   and ignores Space and the mic button, so it never listened again until the app
   was restarted; the pill showed a red LISTENING. Fixed at the source, plus a
   self-heal in `StartAutoListeningIfReady`. Reproduced live.
2. **"Mic off. Nothing was heard." every 45 seconds.** Each Auto restart reset
   "heard anything", and the 45 s stray-Space timeout then fired while the
   candidate answered (inaudible in Interview mode); the Auto loop turned the mic
   straight back on. Seen repeatedly in the owner's 1.0.25 log. Auto now has one
   idle rule: 15 minutes of silence pauses Auto until the mic is clicked.
3. **Acknowledgement in front of the question.** "Got it. So walk me through your
   resume." was not a question (two sentences, starts with "So"). New:
   `PromptBuilder.IsAcknowledgement`, `StripLeadingDiscourse`, and request phrases
   ("let's talk about", "I'd like to hear about", "I'm curious about").
4. **The system-audio boundary fallback could never fire on punctuated speech.**
   It trusted the provider's UtteranceEnd for 1.5 s, but a punctuated question
   must be quiet 2.8 s first and Deepgram sends the signal ~1 s after the last
   word. It now counts if it arrived after the last transcript change. Because it
   can now fire, it explicitly refuses acknowledgements and interviewer asides
   ("let me pull up my notes", "one second").
5. **Questions split at a pause lost their head.** Deepgram endpointing is 300 ms
   and punctuates each piece: "What is the. Difference between...?" sent only
   "Difference between...?", "Can you walk me. Through your last project?" sent
   "Through your last project?". The normaliser now rejoins pieces that cannot
   end a sentence, and keeps the one context sentence a question points back to
   ("...led a team of six. Walk me through that.", "What is Python? And where
   have you used it?").
6. **One revised word brought back the whole interview.** In Auto the transcript
   is never cleared, and the answered part was matched word for word; a
   partial-to-final revision anywhere in it returned everything as new speech.
   `UnconsumedTranscript` now tolerates a revision in the last 10 answered words
   and cuts at the recogniser's punctuation.
7. **Words already judged not a question blocked the next one.** A rejected prefix
   (small talk, the candidate reading our answer aloud) stayed in front of every
   later question. After a 3 s pause it is now set aside. Plus: a sentence the
   provider never punctuated ("Why did you choose that") is answered after the
   provider's end signal and 4 s of quiet instead of waiting forever, and the
   continuation clock now starts when the tail was spoken, not when the answer
   finished streaming.

Also: Auto no longer shows the Manual hint ("Press SPACE...") or a red MUTED; it
says STARTING, PAUSED or GETTING READY and explains what it is listening to.
Tests: `tests/CleanerTests/AutoQuestionTests.cs`. Developer builds accept
`REPLYSIS_AUTOTEST=1` to open straight into Auto and log each sent question;
release builds do not contain it.

---

## Practice-mode Auto ignored follow-up questions; Short / Detailed answers (2026-09-28, Windows 1.0.26)

Client-side only, no backend change.

**The bug.** A tester in Practice mode (system audio plus microphone) with Auto on
reported answers arriving 2 to 3 minutes late. The server showed her requests
simply stopped. Cause: the read-back guard (`IsReadingOurAnswerBack`), which
ignores the candidate reading our answer aloud, compares vocabulary with the
answer on screen and fires at 55% overlap. A follow-up ABOUT the answer shares
its vocabulary by nature. Replayed against her real answer: "Why did you move
from Baxter Pharmaceuticals to Ava Inc?" scored 0.80, "Can you tell me more
about your experience as a QC lab supervisor at Ava?" 0.83, both ignored. Auto
then sat silent until an unrelated question came along.

**The fix.** `AutoTurnRules.IsQuestionToTheCandidate`: an utterance that opens
like a question (what/why/how/can/tell/walk...), whose second word is not first
person, and that addresses "you/your", is never treated as read-back. Our
answers are first person; interviewer questions address the candidate. A bullet
read aloud that opens with "How I prioritize..." stays a read-back because of
the first-person check. Regression tests in `AutoTurnTests.cs` use her answer.
If the Mac has an equivalent echo/read-back guard based on word overlap, it has
the same hole.

**Short / Detailed.** New "Answer length" cards on the Setup page, saved as
`AppConfig.DetailedAnswers` (default false = Short = the old behaviour, where
length follows the question). Detailed appends a widening line to the per-type
length rule in `PromptBuilder.WidenForDetailedAnswers`: 2-3 spoken paragraphs
(45-75 s) for open questions, 3-4 sentences for yes/no, preference and
drill-downs. It never widens code, logistics, availability, salary, closings,
candidate questions, context statements, locked-fact corrections, or work
authorization. The wording has not been measured against the live model yet.

---

## Setup step, Finish flow and screen-capture lifecycle (2026-09-28, Windows 1.0.25)

Client-side only. Nothing here touches the backend, so the Mac needs no server work.

**Setup step, then Interview step.** The window now opens on a full-page Setup
(resume, job details, and the Auto/Manual and Interview/Practice choices each
with a plain explanation) and a pinned Start Interview button. Start Interview
slides into the Interview view and collapses the resume sidebar. Two things
bit us while building it and are worth knowing if the Mac copies the flow:

- Picking Auto on Setup must NOT start listening. `StartAutoListeningIfReady`
  returns early while `_inSetupStep` is true. Auto listening begins on the next
  transcript poll after the step changes.
- WPF `GridLengthAnimation` interpolates `.Value` and always returns Pixel
  units, so animating a column back to `1*` collapses it to about 1px (a black
  screen). Animate to a pixel width, then snap to Star on completion.

**Screen capture lifecycle (behaviour unchanged while interviewing).** The
prepared-shot timer no longer runs on Setup, on Past Sessions, or after Finish;
before, finishing only cleared the prepared image and the timer kept capturing
the desktop behind Past Sessions. It now starts only once an interview has begun
and Setup is left. The 2s / 15s / 5 min / 90s timings are untouched.

Watch-screen stays ON by default. A parallel edit had flipped
`WatchScreenEnabled` to off and rewritten the Settings copy as an opt-in. That
reverses the owner's 2026-09-17 decision (continuous capture is intentional,
answers about the screen depend on a shot already being ready), so it was put
back, along with its test. If the Mac has an equivalent default, leave it on.

**Finish.** Finish stops the microphone without sending the partial sentence,
waits up to 5s for the encrypted transcript writer to drain, then opens Past
Sessions. It refuses while an answer is still streaming. Starting again from
Setup creates a fresh session file rather than reusing the finished one.

**Microphone resume.** Unmuting deletes `pause.flag`, but an engine restart can
recreate it a moment later, leaving the UI saying LISTENING while every
heartbeat stayed paused. `ConfirmCaptureResumedAsync` re-checks at 40/100/250/
500 ms, clears a reappeared flag, and if it never clears shows "Microphone could
not start. Press Space to retry." The Mac's FIFO pause path may have the same
window between the toggle and the engine restart.

**Privacy of the diagnostic log.** Sign-in email, resume file names, and raw
HTTP response bodies are no longer written to the local log (status codes only).

**Copy.** 408/504/generic failure messages no longer promise "No credits were
used", because that depends on the backend refund path being deployed. Visible
text still has no dashes or middle dots.

Also in this build: sign-in window recolor and motion to match the website, the
profile dropdown closes when you click away, and slower mouse-wheel scrolling on
Setup.

---

## Practice mode now keeps listening while an answer streams (2026-09-27)

Interview mode (system audio only) already kept the mic open while an answer
streamed, so a question arriving mid-answer wasn't lost. Practice mode (system
+ candidate's own microphone) did not: `_preserveAutoCapture` in
`MainWindow.xaml.cs` was gated to `CaptureMode() == "system"`, so every
Practice-mode answer paused capture and missed whatever the interviewer said
during it.

The gate existed on a real worry - an open mic in Practice would also hear the
candidate reading the answer back, and that transcript could misfire as the
next question. But that exact case already had its own guard a few lines
later, `IsReadingOurAnswerBack`, which is applied whenever `CaptureMode() !=
"system"` regardless of whether capture paused. So the pause was redundant
caution stacked on top of a check that already covered it, and it cost every
word said while an answer was streaming. Removed the system-only restriction;
`_preserveAutoCapture` now applies to Auto turns in any capture mode.

All 25 suites still pass. Flagged in `RELEASE_AUDIT_2026_09_27.md` as blocker
#2 for the controlled-test build; this closes that one, but it still wants a
live Practice-mode session where the interviewer talks over the candidate
reading an answer, to confirm the guard actually holds outside test data.

If the Mac client mixes candidate and system audio in a Practice-equivalent
mode, check whether it has the same reading-back guard before mirroring this -
without it, keeping the mic open here would be the "answer vanishes mid-read"
bug this file's history keeps coming back to.

---

## Prepared screenshot: skip the encode when the screen has not moved (2026-09-24, from the Mac's finding)

The Mac measured its idle cost to the prepared screenshot: every 2s it captured,
scaled and JPEG-encoded the full screen, THEN compared a 16x16 signature to
decide whether to upload - so a screen nobody touched paid the full encode and
threw it away. It flagged the same shape on Windows: ScreenAnalyzer computed the
change signature but only AFTER EncodePng + the palette reduction had already
run, so the prepared-shot loop encoded an unchanged interview screen over and
over for pictures the upload then skipped.

Fixed the same way the Mac did: the signature comes off the raw bitmap first,
and CaptureScreen now takes a skip predicate. When the caller says the screen is
the one it already holds an id for - the exact condition the upload already
trusted (id still fresh, signature within MinSignatureChange) - CaptureRegionCore
returns an empty array before the encode. The prepared-shot path treats empty as
"unchanged, do nothing". On-demand F8 passes no predicate and always encodes.

Proven in suite 19 against the REAL CaptureScreen: an unchanged screen returns
empty (no bytes, no encode), a changed screen still encodes. All 23 suites pass,
0 warnings.

Thanks for the catch - it's battery on a laptop in a long interview, on top of
the animation-composition cost from before.

---

# What the Windows app learned, for the Mac app

Hand this to the Mac session. It is written to be read cold, by someone with
no memory of the Windows work.

Everything here came from one person testing in front of a real screen. None
of it was found by reading code, which is why the reasoning matters more than
the diffs: the same mistakes are waiting in any client that talks to the same
backend.

---

## Tell people to turn the microphone off in a real interview (after 1.0.18)

Added 2026-09-15, Windows committed, not yet released. Copy it on Mac.

**Why.** One mode opens computer sound and the microphone together, and Auto
cannot tell who spoke. Read-back detection catches a candidate reading the
answer on screen, and the question filter ignores "okay", "yes" and speech of
several sentences. What still gets through is the candidate's OWN answer spoken
as one sentence of five or more words: Auto can take it as a new question and
replace the answer. In a real Zoom, Teams or Meet interview the interviewer
arrives through computer sound, so turning the microphone off removes that case
entirely. People only do that if they are told, so the app now tells them.

**What changed, with the exact words used on Windows:**

- Settings, LISTENING info card, second sentence added: "In a real Zoom, Teams
  or Meet interview, turn off Use my microphone below, so only the interviewer
  is heard."
- Settings, "Use my microphone" switch description is now: "Turn off for real
  interviews, so your own voice is never taken as a question. Keep on to
  practice alone."
- Toolbar: the first time AUTO is chosen in a launch with the microphone on,
  the AUTO | MANUAL switch is replaced for four seconds by: "Real interview? Mic
  off in Settings". Once per launch.
- Website how-it-works guide carries the same advice (already live).

## Deepgram: a server that closes at once no longer loops forever (after 1.0.18)

Found by audit 2026-09-15, fixed in the shared engine, not yet released.
`run_deepgram()` reset its failure count on every successful handshake, so a
server that accepted and then closed immediately (no credit mid-session, a
policy refusal, a proxy that drops websockets) was reconnected in a tight loop
and never handed over to Speechmatics. A session shorter than
`_DEEPGRAM_HEALTHY_SECONDS` (5 s) now counts as a failed connection with
backoff, and two of them hand over. Proved against a local server that accepts
and hangs up: two sessions of 0.0 s, then Speechmatics came online. The contract
test "Deepgram instant closes count as failures" guards it.

## Shutdown opened a second paid session on the way out (older bug, fixed after 1.0.18)

Found by audit 2026-09-15 and present before Deepgram. When shutdown.flag was
written, MixedStream raised to end the session, the Speechmatics endpoint loop
caught that as a failed endpoint, opened a fresh session on the next region,
then slept the reconnect delay before noticing the flag. Timed with the flag
written at a known moment: the pre-Deepgram engine (e02d14d) took 24.6 s to
exit, which is longer than the app's 6 s graceful wait, so the app killed it
and the session was stranded. The current engine took 4.6 s and still opened
the extra US session. The except block now checks the flag first and returns:
measured 0.4 s to exit, no second session. The Mac engine has the same loop, so
this applies to Mac as soon as it takes the shared engine.

---

## One header row, and the window opens wide enough for it (2026-09-20)

The row of controls needs about 1,180 logical pixels and the window opened at
980, so "Read screen" was drawn over "Practice". A two-row header fixed it but
the owner preferred the single row with full labels, so the row stayed and the
window grew: opens at 1240, minimum 1180 (was 980 / 820, DefaultMainWindowWidth
880 -> 1240). Measured afterwards: the listening group ends at 1122 and Read
screen starts at 1391 (physical pixels at 150% scaling). Mac: check the same
thing, a toolbar that fits only on a wide display is the same bug there.

---

## Why the app was not running any more (2026-09-22, with the Mac)

Both platforms had the same symptom: found not running, nothing in the log. The
Mac added terminate logging and it named the cause within minutes. Windows now
does the same, and the log survives the next launch, so the answer is readable
after the fact instead of only in the moment.

The Mac found its close button called terminate outright, so one mis-click ended
the app mid-interview. Ours did exactly the same: the cross called Close() with
no prompt and no trace.

What changed here:

- Closing while the app is listening or answering asks first. Closing an idle
  window still closes it immediately, because a confirmation nobody needs is how
  people learn to click through the ones they do need.
- Every exit is named: which button was pressed, whether the close was
  cancelled, what the app was doing, and the process exit code.

Verified by driving the real app: with the app listening, the cross raises a
dialog that is the foreground window and stays open; No keeps the app running;
Yes closes it and logs "Closing while working (listening=True, answering=False),
confirmed by the user".

Ctrl+Shift+F4 deliberately still does NOT ask. It exists for the case where the
window is hidden and there is no taskbar button to reach - somebody walks in and
it has to be gone now - and a prompt would defeat the one thing it is for. It
writes its own log line, which is what was missing before. The Mac has the same
chord and takes the opposite view; this is the owner's call, not ours.

---

## An animation anywhere costs a fifth of a CPU core (2026-09-22)

The Windows window sets AllowsTransparency, which makes Windows render it in
software and push the whole surface on every frame. The consequence is worth
knowing on both platforms: an animation anywhere in the window costs roughly one
percent of a CPU core per frame per second, however small the thing being
animated is.

Measured on this app, on a 24 core laptop, as a share of ONE core:

    idle, pulsing dot at 60fps        21.4%
    idle, same dot at 10fps           10.3%
    idle, dot static                   1.4%
    listening, glow breathing forever 28.6%
    listening, glow breathes 3x        8.0%

The dot was a 5x5 ellipse next to the session timer. It was started by a Loaded
trigger and ran for the life of the process, and it alone was the whole idle
cost. Both decorative dots are static now.

The microphone glow now breathes three times when listening starts and then
holds a steady glow. The movement is what says the state changed, which is the
moment it carries information; the steady glow says the same thing afterwards
for nothing. An hour of breathing is battery a candidate may need.

If the Mac has continuous animations in a layered or transparent window, this is
worth measuring there too. Minimising the window does not help: it is not the
drawing that costs, it is the composition of the whole surface per frame.

---

## Answer history: getting back an answer that was taken away (2026-09-22)

Built on Windows, matching the Mac's item 5, with one deliberate difference.

The case, in the owner's words: the answer changes, or it moves to the next
question because of a random voice, and the candidate wants the previous answer
at that instant. Ctrl+Alt+Left and Ctrl+Alt+Right step through this session's
answers, there is a "3 of 7" counter beside the Thinking line whose own button
jumps back to the newest, and everything comes from memory: no API call, no
credit spent, nothing to wait for.

The difference from the Mac, and please match it: while the user is reading an
older answer, a new answer does NOT take the screen. It is recorded, the counter
grows, and a badge says "2 new answers". Following the newest resumes by itself
when they step forward to it. Showing each new answer immediately is right when
nobody is browsing and wrong when they are, because it recreates the exact
problem the feature exists to solve, one second later.

Cap is 60, and dropping the oldest never slides the screen onto a different
answer. Clearing the conversation and starting a new session both clear it, so
the arrows can never reach into a previous interview.

New file AnswerHistory.cs holds all of it; suite 21 has 31 cases.

A live run through the real app found something the unit tests could not: starting
to listen cleared the answer box, so the moment the interviewer began the next
question the recovered answer was wiped. Fixed. The run now reads, in order:
3 of 3, then 1 of 3 after stepping back with the first answer restored, then
1 of 4 with "3 new answers" and the SAME answer still on screen, then 4 of 4
after pressing the counter. The log line "Answer 4 kept without taking the
screen: the user is reading 1" is the one to look for.

---

## The Microsoft Store is now the primary Windows channel (2026-09-22)

The owner reversed the plan: the Store is the recommended Windows download and
the signed .exe is deferred until Azure Artifact Signing works. His reasoning is
SmartScreen - a brand new publisher's direct download shows "Windows protected
your PC", and a fresh certificate does not clear that immediately because
reputation has to build.

What that changed here, and the rule the Mac should match if it ever ships
through an app store:

- A Store package update closes the app to install. So the check happens once,
  at launch, before the main window is created, and never again for the life of
  the process. A user who opened Replysis at 9 AM and is still in it at 8 PM is
  left completely alone, whatever was published at lunchtime. No popup, no
  restart, no close.
- Only an update Microsoft marks mandatory in Partner Center blocks a launch.
  An ordinary one is left to the Store's own background service, which installs
  it while the app is closed.
- The gate is never a locked door: a Store that is unreachable, a check that
  times out (8s) or an install that fails all let the user straight into the
  app with the version they have. Being a version behind beats being locked out
  ten minutes before an interview.
- The channel is decided at runtime from the package identity, not at compile
  time, so one binary behaves correctly whichever way it was installed. Velopack
  is never entered on a Store install.

New files: StoreUpdateRules.cs (the rules, testable with no Store, no network),
StoreUpdateService.cs (the WinRT calls), AppUpdates.cs (the one place that knows
which channel this copy is on), UpdateRequiredWindow.xaml (the branded gate).
Suite 20 covers the rules.

Two things worth knowing before touching this:
- MainWindow is no longer created by App.xaml's StartupUri. It is created after
  the gate, which is the only way to have a moment before the window exists.
  ShutdownMode is OnExplicitShutdown until it is shown, or the app would exit in
  the gap where no window is open.
- The app project moved to net8.0-windows10.0.19041.0 for the Store projections.
  SupportedOSPlatformVersion stays at 10.0.17763.0, so the supported floor did
  not move. The test project had to follow or it cannot reference the app.

Verified unpackaged: app builds, starts, main window opens, 20 suites pass. The
Store path itself can only be proved by a build installed from the Store.

---

## Turn-taking measured against the Mac's burst test (2026-09-22)

The Mac's (a) was a real hole here: a tail beginning with "and" was merged even
when it asked about something new, so three questions could become one answer.
AutoTurnRules.AsksItsOwnQuestion() now ends the merge for any tail that opens in
interrogative form with a subject of its own, while a tail that points back
("and where have you used it?", "with an example") still merges. Suite 17.

Measured on Windows by feeding latest.txt the way the engine does (spoken tests
are useless on this laptop: the default output is a TV that is off, so the app
hears only room noise - itself worth noting, a default output that does not
respond to loopback leaves the app deaf):
- 8 questions, 2s apart: 8 answered, 0 merges.
- 8 questions, 0.5s apart: 7 answered, 0 merges.
- "What is garbage collection?" then "And what is a memory leak?" 1.2s later:
  answered separately. Then "and where have you used it?" merged and re-answered
  the whole question, which is the behaviour the Mac describes.
- Several finished questions with no pause: the answered part is stripped and the
  newest question is answered (StripAnsweredPrefix), matching the Mac's (b).
- The merge window was already 4s here, measured from when the new speech started,
  which is what the Mac moved to.
- The "waiting for a complete question" log now carries the text it judged, so the
  next person can tell a half-spoken sentence from a misread transcript.

---

## Deaf-but-alive engine, and audio recorded while disconnected (2026-09-22, from the Mac's report)

Answering the Mac's two questions: Windows had both problems.

- **Deaf but alive.** Windows does detect it (SpeechHealth: speech heard, no words,
  engine still ONLINE) but only showed "Not transcribing. Restart the app." and
  waited for the user. Mid-interview that is not a recovery. It now restarts the
  engine itself, at most once a minute, showing "Reconnecting speech". A monitor
  that only restarts dead processes never sees this, on either platform.
- **Garbage answers after a reconnect.** BufferedMixedStream is created once per
  run_deepgram call and kept across reconnects, so after a drop it held every
  chunk recorded while disconnected and the new session transcribed all of it.
  New drop_stale() keeps the newest 15 chunks (1.5s) and throws the rest away;
  it runs on every session after the first, so the opening handshake still keeps
  speech. Simulated with 20s buffered: 18.5s dropped, newest 1.5s kept, short
  buffers untouched. Engine backoff for reference: Deepgram 1->8s, Speechmatics
  3->30s (no 60s wait on this side).
- Tests: test_engine_contract.py covers drop_stale, the first-session exception
  and the 15-chunk window.

---

## A prepared screenshot id could outlive the image (2026-09-21, found on Mac)

Reported from the Mac side, confirmed and fixed on Windows.

- UploadPreparedShotAsync skips the upload while the screen has not changed,
  which is right, but it also did `_preparedShotIdUtc = DateTime.UtcNow` on every
  skip. The client clock therefore never aged, while the server deletes the
  cached image 90s after the upload (STASHED_IMAGE_TTL_MS). A problem statement
  read for minutes - the exact case the feature exists for - sent a question
  carrying an id whose image was already gone.
- Fixed: the clock now measures the upload. An unchanged screen is uploaded again
  once the id passes 45s, so a fresh id always exists before the 60s client max
  age and well inside the server's 90s. ScreenShotRules.cs holds the three ages;
  suite 19 pins them in order (45 < 60 < 90).
- Also from the Mac's notes: the 40ms transcript poll now drops to 250ms whenever
  the app is not listening or answering, and returns to 40ms instantly. Measured
  idle CPU 21.0% -> 19.4% of one core, so the poll was not the main cost.
- OPEN, both platforms: the Windows app burns about 19% of one core while idle
  and doing nothing. Thread sampling shows a single thread at 13%, not rendering
  (minimising does not help) and not the engine (1.4% in its own process).
  Worth profiling properly before release.

---

## Interview / Practice: the audio source is a toolbar switch (2026-09-20)

Owner: "everyone attends interviews in meetings, this is the main part". The
microphone choice was a Settings checkbox, people left it on in real interviews,
and the app then heard the candidate's own answers and took them as questions.

- One toolbar control now holds both choices, separated by a hairline:
  [Auto | Manual] : [Interview | Practice].
  - Interview: meeting audio only (engine --mode system). Your voice is never heard.
  - Practice: meeting audio + microphone (--mode both), for practising alone.
- Named for the situation, not the hardware. Tooltip on the group says what is
  being heard ("Hearing the meeting only" / "... and your microphone").
- Same preference as the Settings switch (AppConfig.MicCaptureEnabled), so they
  cannot disagree; Settings text now names Interview / Practice too.
- **Default for new installs is Interview** (MicCaptureEnabled now false).
  Existing users keep their saved choice.
- Switching restarts the engine (~1s). Asked for mid-question, it waits and lands
  when the question is done (ApplyPendingAudioSourceChange).
- Two tips, each shown at most once per run, each one click to act on (the
  in-app alert can now carry an action button):
  - Practice + a meeting app running (Zoom, Teams, Webex...) -> "In a real
    interview?" with "Switch to Interview".
  - Interview + listening + no meeting app + nothing heard for 3 minutes ->
    "Practising on your own?" with "Switch to Practice". This is the Google Meet
    case too, since a browser tab cannot be detected.
- Rules in AudioSourceRules.cs, tested in suite 18 (AudioSourceTests).
- Mac: same control, same names, same default.

---

## Visual refresh of buttons and glass, version 1.0.21 (2026-09-18)

- Made with ChatGPT, reviewed before commit. Visual only: shared button styles in
  App.xaml (PremiumPrimaryButton, PremiumSecondaryButton, glass surfaces),
  Glass.ApplyButtonMaterials so button fills follow the opacity slider while text
  stays crisp, green accents replaced with neutral silver, "READ SCREEN" now
  "Read screen" with a vector icon, AUTO/MANUAL selection uses the shared glass
  surface. The Read screen and compact pills became real Buttons (Click with
  RoutedEventArgs instead of MouseLeftButtonDown).
- Not touched: screen capture timing, stealth, the pin, turn-taking, prompts.
- Version bumped to 1.0.21 in InterviewCopilot.csproj and Package.appxmanifest.
- Mac: optional; adopt the neutral palette if it should match.

---

## Transcription must survive a long interview, and Auto must keep turns apart (2026-09-17)

Found by running a 12-question mock interview through the real app, and by the
owner's own session log.

- CRITICAL: the temporary transcription token lasts an hour, and the engine holds
  it for the life of the process. After an hour a real session lost Deepgram with
  401, fell back to Speechmatics with the same stale key, was refused, printed
  FATAL and stopped for good: silence for the rest of the interview, with the
  question box empty and "firing AI (0 chars)" on every Space.
  - The app now renews on the engine's own words (Refused with 401, API key
    rejected, not_authorised, Not Authorized), not only on an exit code;
  - renewal may happen as often as needed, not once per run;
  - and a timer renews the token when under 8 minutes remain, while idle.
  - Mac: same failure applies wherever a temporary key is passed once at start.
- Auto mode turn-taking (AutoTurnRules.cs, tested in suite 17):
  - a continuation must start within 4s of the last submission, so the next
    question's opening words are not glued onto the previous question;
  - spelled-out noise ("Capital m o t o g p f") is never a continuation;
  - a corrected or re-delivered copy of the question just answered is not a new
    question (recognition drops words: "do you have questions for me" came back
    as "do you have for me" and was answered again);
  - the question remembered is the one actually sent, not the shorter text the
    decision was made on;
  - a transcript that still opens with the answered question has it stripped, so
    the interviewer's reply is judged on its own;
  - "Can you tell me" and other bare request openings wait for the rest;
  - "reading our answer back" now compares meaningful words only: it was
    ignoring real questions that shared "you", "the", "to" and "work".

---

## The candidate stops asking questions after the first one (2026-09-17)

- Owner: when the interviewer keeps saying "anything else?", the app kept asking
  new questions, which gives the copilot away.
- The invitation detector was an exact-phrase list: of 20 ordinary wordings it
  caught 7. "Any more questions?", "Any final questions?", "Do you want to ask
  anything else?", "Anything else?" all reached the model, which asked again.
- Now InvitationPattern (regex) catches the general forms, excluding "any
  questions on the approach before you start coding?"; and once the candidate has
  been invited, short follow-ups ("Anything else?", "Did that help?", "Was that
  clear?") also count, but never before (mid-interview "Anything else?" asks for
  more on the last answer).
- The first invitation still asks ONE question; every later one gets a local reply
  with no question, varied so no sentence repeats in a row, and "Did that help?"
  gets "Yes, that was really helpful..." instead.
- Tested: 20/20 wordings handled, 0 of 36 normal questions (with and without the
  invitation earlier) wrongly closed. Suite 16.

---

## Fixes from replaying two real interviews (sessions 411 and 413, 2026-09-16)

Both sessions were replayed turn by turn through PromptBuilder with the real
history, and the problem turns re-run against the live model.

- "Can you tell me / describe / walk me through / please describe ..." was YesNo
  and got 1-2 sentences: 14 of 31 turns in one interview. A polite request prefix
  is now stripped and the rest classified; "your (past) experience/background/
  resume" is Intro. Suite 16, InterviewTurnTests.
- "How do you see a role like this fitting into that path?" matched the screen
  phrase "do you see" and went to the screen reader, which replied with template
  text ("SAY THIS ... [your previous company]"). "do you see"/"can you see" now
  count only when they point at something ("this code", "my screen"), never at a
  role, "yourself" or a future. "How/where do you see" is General.
- Visa and work status ("what is cap extension?", H-1B, OPT, EAD, sponsorship)
  is YesNo with a reminder to state only what the facts give, never explain rules
  or timelines, never say "profile" aloud. The old example invented "no
  sponsorship needed for the next two years".
- "What are your strengths / why should we hire you" have their own format (two
  strengths with proof from the facts) instead of "why this company".
- Collaboration with researchers/cross-functional teams is Situational.
- After the candidate's questions, a long interviewer turn (45+ words, no
  closing question) is a ContextStatement, and that acknowledgement no longer
  asks another question.
- Every answer: never claim a tool, library, version or cluster size not named
  in the facts (a real answer invented Horovod, NCCL 2.14, 4-to-16 GPUs).

---

## Audit fixes on today's changes (2026-09-17)

- Engine: static needs both >5% of samples at the rail AND a zero-crossing rate
  above 0.3, so a loud voice clipping on a hot mic is never muted as static.
- Engine: after 3 searches the mic search keeps retrying every 30s instead of
  stopping; a headset unplugged during three silent searches left it deaf.
- Prompt: "What is Kafka and how have you used it?", "What is the difference
  between X and Y?" and "pros and cons" questions are no longer treated as plain
  definitions (the whole clause became the term, matched nothing in the resume,
  and the answer was told never to claim Kafka). DefinitionTerm keeps dots inside
  names, so "What is Node.js?" is Node.js, not Node.
- Ctrl+Alt+R in compact mode raises the compact window instead of showing the
  hidden main window over it.

---

## Pin in front, Ctrl+Alt+R, and a mic that dies mid-interview (2026-09-17)

- Stealth mode hides the window from the taskbar and Alt+Tab, so once another
  window covered it, or it was minimized, the owner had no way back to it.
  - New pin button left of Minimize. Pinned (default, AppConfig.KeepOnTop = true)
    keeps the main window Topmost; click to unpin; remembered.
  - Ctrl+Alt+R from any app restores and raises the window (GlobalHotkey
    OnBringToFront, BringToFrontChord). Not swallowed, so AltGr+R still types.
  - Minimize tooltip says Ctrl+Alt+R brings it back.
  - Mac: the same problem exists wherever the window hides from the Dock/Cmd+Tab;
    give it a pin and a global shortcut.
- Engine microphone, on top of the static guard below:
  - a mic that worked and then gives nothing at all for ~10s (unplugged, driver
    stopped, locked by another app, read errors) is searched for again;
  - hearing a voice resets the search count, so every loss gets 3 tries;
  - a search waits until system audio has been quiet for 2s, because it holds
    up reading and would otherwise cost the interviewer's words;
  - read errors are logged once per 50, not every chunk.

---

## Microphone search never picks static (2026-09-17, shared engine)

- On the owner's laptop every input opened through DirectSound at 16 kHz mono
  returned white noise at full scale (RMS about 19,000, 15% of samples pinned,
  zero-crossing rate 0.5), the built-in mic array included. The same devices
  through MME read a quiet room normally.
- When the chosen mic was silent, _find_a_microphone_that_hears picked the
  loudest input, which was always that static, and mixing it in drowned the
  system audio too: nothing was transcribed, mic on or off in practice.
- Now: _is_capture_noise() flags a buffer with more than 5% of samples at the
  rail; DirectSound inputs are never offered as a switch; static from the open
  mic is replaced with silence and triggers a new search; the search runs up to
  3 times (one probe can land in a pause). Tests in test_engine_contract.py.
- Mac: the Mac mic path does not use DirectSound, but take the engine for the
  static guard.

---

## "Java is", never "Java's"; off-resume terms connect to the real stack (2026-09-17, latest)

- Owner: answers must open with the name written out, "Java is", never "Java's".
  DefinitionReminder now requires that (with A/An/The when English needs it), and
  the voice rules make it the one exception to "contractions throughout".
- Owner's loaded resume was an ML resume with no Java, so "What is Java?" rightly
  claimed nothing, but read as a textbook. For a term NOT in the resume the answer
  now explains it properly, then ends with one honest sentence connecting it to
  what the resume does show ("Most of my own work is in Python..."). Tested on an
  ML, a Java backend and a frontend resume: it used Python, Java and JavaScript
  respectively and never claimed the term. No resume: no connection sentence.
- Tests added to suite 15.

---

## Answers with real substance, across question types (2026-09-17, later)

- Owner tested the previous change: "What is Java?" came back as two thin sentences
  with filler ("basically", "pretty smooth"). Their approved target: what it is, how
  it works, why it matters, about 30 seconds, spoken, tied to their own work.
- Definition answers: 4-5 sentences with the real mechanisms, still picked by
  whether the term is in the resume (see the entry below).
- Technical: 30-45 seconds with specific mechanisms and trade-offs; one clause of
  own work only if the topic is named in the resume; never claim a tool that is not.
- WhyRole: never invent facts about the company when no company or role was given
  (a test produced "you've invested in Kubernetes" with nothing to go on).
- Situational: no more "P1: a real past situation", which made the model invent a
  whole incident. Approach step by step; an example only from the resume.
- DetectType: "How do you handle a disagreement/pressure/feedback..." is Situational,
  not Technical.
- System prompt: length now matches the question (quick ones 1-2 sentences,
  technical 30-45s, stories 45-60s). Voice rules: the approved Java answer is the
  example, and filler words are banned instead of invited.
- Measured on 12 question types with the real prompts and the live model.

---

## "What is X?" answers start from the candidate, checked against the resume (2026-09-17)

- Owner tested 1.0.20: "What is Java?" answered "Java lets you write code that runs
  on any platform with a JVM", with GC tuning and Java 17 records under MORE TO SAY.
  Read as a textbook. Banning "X is a" had only moved the definition into "X lets
  you": 10 of 12 live answers opened that way.
- PromptBuilder now picks the definition format line in code. DefinitionTerm()
  pulls the term out of the question; FactsMention() checks every meaningful word
  of it against the resume (short words like Go need a capital); DefinitionReminder()
  returns one of two lines naming the term:
  - in the resume: the first sentence says where it sits in your work;
  - not in the resume, or no resume: never say you use it, open with why it matters.
- Why in code: told to check the resume itself, the model still said "Rust's the
  language I use" and "Terraform is the tool I use" for a candidate with neither.
- Live model, real prompts: on-resume terms 6 of 6 open from the candidate's work,
  off-resume terms 0 of 9 claim use. MORE TO SAY asks for a gotcha, trade-off or
  alternative, never spec facts or version features.
- Tests: suite 15, DefinitionVoiceTests. Mac: port the three methods and pass the
  resume into your format reminder the same way.

---

## Recording saved marker written only when it is true (2026-09-17)

Shared engine fix, found by a second external review.

- The app waits for recording_saved_<id>.flag when a session ends, then encrypts
  the WAV. The audio loop wrote that marker on every 100 ms cycle whenever no
  recording was running: about 36,000 file writes an hour. Worse, the cycle after
  a recording stopped wrote it while the background save was still writing the
  file, so the app could encrypt half a recording and leave the raw WAV behind.
- Now the loop calls mark_nothing_recorded(), which writes the marker once, and
  never for a recording this engine started. Only save_recording() marks a real
  recording saved, after closing the file. A session that ends before any audio
  was recorded still gets its marker, so the app does not sit out its timeout.
- Windows waits for the marker only when the session was saving audio
  (isRecording && _savingSessionAudio), on New Session and on exit.
- test_engine_contract.py checks all of this. Mac: take the shared engine, and
  gate your own wait the same way if you have one.

---

## Recordings off by default, screen keys switchable, F12 moved (2026-09-17)

Owner's decisions after an external release review. Continuous screen capture
is intentional and was NOT changed: every 2s while listening, every 15s for 5
minutes after mute, Read Screen and F8/F9 as before.

- Session audio recordings: every session used to write record.flag, so the
  engine recorded mixed audio for up to 90 minutes, kept it encrypted for 7
  days, and nothing ever played it back (the Sessions panel only deletes it).
  Now off by default behind a Settings switch, "Save session audio"
  (AppConfig.SaveSessionAudio, default false; old config files load false). When
  off, StartNewSessionAsync removes any stale record.flag. The status label says
  LISTENING instead of RECORDING unless audio is actually being saved.
- F7, F8, F9: plain keys still read the screen from any app by default. A new
  switch, "Screen keys work in every app" (ScreenKeysEverywhere, default true),
  hands those keys back to other apps when off (an IDE uses them for debugging),
  and Ctrl+Alt+F7, F8 or F9 always work.
- F12 opened a support debug window and swallowed F12 from every app, which is
  browser DevTools and an IDE's go-to-definition. It is now Ctrl+Alt+F12 only
  outside Replysis, and every "Press F12 for details" message says Ctrl+Alt+F12.
- Ctrl+Alt chords can arrive as WM_SYSKEYDOWN, so the hook promotes those to a
  normal press only when Ctrl is held too; Alt+Space and Alt+Tab stay untouched.
- Tests in suite 14 cover the key rules and all three defaults.

---

## Update check honesty, overlay height, CI runs the tests (2026-09-17)

- Settings "check for updates" said "You are up to date" when the check FAILED:
  a network error, a timeout and "no newer version" all returned the same null.
  UpdateService.CheckForUpdateAsync now returns an outcome (Staged, UpToDate,
  NotInstalled, Failed) and Settings shows the failure message on Failed. The
  quiet launch check still uses CheckAndStageAsync and behaves as before.
- Compact overlay transcript: 1.0.20 removed the three-line cap, but with no cap
  a long turn grew the overlay past the bottom of the screen. It now caps at
  eight lines (152px), scrolls beyond that with the scrollbar hidden, and keeps
  the newest words in view.
- CI (verify-windows.yml) only compiled. It now runs CleanerTests, the engine
  contract and the output pipeline tests on every push.

---

## Closing turns, second pass (after an external review, 2026-09-17)

An outside review ran exact sentences through the 1.0.20 classifier. Every one
of its findings reproduced on the build, and all are fixed:

- "We'll be in touch with next steps, but first can you explain your testing
  approach?" returned a goodbye. Strong closing phrases now count only when no
  question or task follows them.
- "Does that answer your question so how would you test this service" (no
  punctuation, as speech recognition often delivers) got a fixed wrap-up. The
  last-sentence split needed punctuation. Now: find where the last invitation
  phrase ENDS and check whether a question word or task follows it.
- "Is there another angle on the role, the tech, or the team that you'd like me
  to focus on?" was not recognised. It is, when it names the role, team or
  company and asks what to focus on; "what other angle would you take to reduce
  latency" still goes to the model.
- A final turn that recaps earlier questions and then thanks the candidate was
  not a sign-off, because the whole turn was scanned for "?" and "question".
  Sign-offs are now judged from the LAST thank-you onward.
- Coding tasks phrased as a task rather than a command ("For this next exercise
  I want a function that...", "The next exercise is a SQL query returning...")
  were only acknowledged. Coding detection now runs first, IsCodingRequest
  recognises task phrasing, and the acknowledge-only rule needs positive
  evidence of an explanation (we, our, the team, the role).
- "Can you think of a specific project where..." was YesNo and got a yes/no
  style answer. Story cues now win over the yes/no opener.
- The system prompt now forbids stating immigration or legal facts (what STEM
  OPT, H-1B or an EAD allows) beyond the candidate's own profile. A real session
  claimed STEM OPT works "without needing an EAD", which is wrong.

Verified against a real 17-turn session run statefully in order (locally only,
never committed; the repository is public): turns 1-11 and 15 go to the model
with sensible types, the first question invitation goes to the model, repeat
invitations and the final thank-you get the short local replies. Tests: suite
12 now has 40 cases, all passing.

---

## 1.0.20: system audio that stays on the call, and closing turns

Windows, 2026-09-17. Both halves apply to Mac: the engine change is in the
shared speechmatics_engine.py, and the prompt change is in PromptBuilder.

### System audio went deaf in a real Google Meet

Owner's own call, microphone off so only computer sound was heard. The log:

    19:37:56  SYSTEM AUDIO (WASAPI loopback): Speakers (2- Realtek(R) Audio)
    19:37:58  FINAL received          <- the one question that worked
    19:38:23  HOTSWAP CABLE In 16ch (VB-Audio Virtual Cable)
    ...then CABLE Input, NVIDIA Broadcast, Sonar Gaming, all silent

Meet played into the Realtek speakers the whole time. After ~3.5s of quiet the
engine assumed it had the wrong device and rotated to virtual cables nothing
plays into. Result: one question in Auto, then nothing; nothing at all in
Manual. One bug, both symptoms.

Pinning to the Windows default is not the fix either: on this machine the
default output IS a VB-Cable. So the rule is now "follow the sound":

- Quiet is never treated as a wrong device.
- After the silence threshold, `_follow_the_audio()` probes a few other
  loopbacks (4 per sweep, 200ms each, cursor covers the rest over time) and
  moves ONLY to one that answers and carries real signal.
- If nothing else has sound either, it stays and says so once.
- The old blind rotation is kept only for devices that hang.

Proven: two runs with 30s of silence showed 0 hotswaps where the old engine
made 4, and a spoken passage transcribed cleanly. NOT yet proven: the case
where sound plays on a different device than the one selected, because the
test voice played through the same device. Watch for ">>> SYS AUDIO found sound
on" in a real call before relying on it.

### Closing turns, and three rules that answered real questions locally

A second model added handling so "any other questions?" loops end and a final
thank-you gets a short goodbye. Good idea, but three of its rules answered
ordinary interview questions with a fixed line and no model call. Each was
confirmed against the shipping code before fixing:

- "Thank you for taking the time to speak with us today. Can you start by
  telling me about yourself?" was answered with a goodbye. Almost every
  interview opens that way. A thank-you now counts as a sign-off only when it
  has no question mark and does not carry on ("let's", "can you", "start",
  "next", "background"...).
- "What other angle would you take to reduce the latency here?" was answered
  "That answered what I wanted to know." Ambiguous phrases were removed, and
  only the LAST sentence of a turn is checked, so "Does that answer your
  question? So how would you test this?" goes to the model.
- A rule treated any 18+ word turn without a question mark as an explanation
  to acknowledge. "So for this next one I want you to describe how you would
  design a URL shortener" was acknowledged, not answered. It now also requires
  the turn not to address the candidate (you, your, walk me, imagine, design...).

Tests: suite 12 has 25 cases, including every sentence above. QuestionType and
DetectType are now internal so the rule can be tested directly.

### Also in 1.0.20

- Settings "check for updates" was broken for everyone: releases are tagged
  v1.0.19 but the parser only accepted windows-v1.0.x. Both forms now parse
  (suite 13).
- Answers are shorter: most 2-5 sentences, 25-40s aloud; MORE TO SAY is 2-3
  points, not 4-6; at most two tools named unless asked.
- A live tip card at the top of Settings: amber "turn your microphone off"
  when the mic is on, green "ready for a real interview" when it is off.
- Compact overlay: the interviewer transcript no longer clips at three lines.
- Version 1.0.20.0 in the csproj and the Store manifest.
- The engine log said "while Speechmatics connects" even on Deepgram. Fixed.

### Space typed in another app no longer toggles listening

The Space hotkey is system wide on purpose (the meeting window has focus in an
interview), but it toggled on every Space and only ignored typing inside
Replysis's own text boxes. The owner's log, while typing a chat message in
another window, showed MUTED / UNMUTED every one to two seconds: each space
between words flipped the microphone.

Now a Space that follows another character key (letters, digits, punctuation,
Backspace) within 1000ms is treated as typing and passed through untouched.
Ctrl, Shift or Win plus Space never toggles, since those are system shortcuts.
A deliberate toggle only needs a one second pause after typing. Ignored presses
log at most once every five seconds. The decision is a pure function
(GlobalHotkey.IsSpaceAToggle) with its own test suite, 14. The Mac hotkey
almost certainly needs the same rule.

---

## Real questions were answered with "Doing really well, thanks!" (fixed after 1.0.19)

Reported by the owner 2026-09-16, fixed on Windows, NOT released yet. The Mac
has the same function in PromptBuilder.swift and almost certainly the same bug.

**Symptom.** Different questions kept getting the identical chit-chat answer,
including real ones. The canned line is returned locally, before any model call,
so nothing in the logs says an answer was invented and the candidate is not
warned: the panel hears "Doing really well, thanks! Excited to be here and learn
more about the role" in reply to a technical question.

**Cause.** `IsSmallTalk` fired when a line under sixty characters merely
CONTAINED a pleasantry ("how are you", "nice to meet"), unless it also contained
one of about twenty hardcoded words: what, why, explain, java, python, sql,
code, project, experience and so on. Anything outside that list was treated as
chit-chat. Real questions that lost:

- "How are you handling state in React?"
- "How are you deploying to AWS?"
- "How are you testing this?"
- "Nice to meet you, shall we start with your background?"

None contain a listed word. All are short. All got the canned reply. The rule
has been there since the first commit, so it has been shipping the whole time.

**Fix: subtract instead of allow-listing.** Take the pleasantry away, take the
filler away (hi, thanks, today, sir, you, doing, and so on), and if any word is
still standing the interviewer asked something, whatever it was about. A list
can only ever name the technologies somebody thought of; subtracting asks the
question the code actually cares about. The phrase list is now one array used
both to match and to subtract, so the two cannot drift apart.

Unchanged on purpose: the sixty character early-out, and `IsGreeting`, which is
tight already (exact "hi"/"hello"/"good morning", plus repeats like "hello
hello" from recogniser artifacts).

**Tests.** New suite 11 in tests/CleanerTests (SmallTalkTests.cs), 21 cases,
calling the shipping PromptBuilder directly rather than a copy: the five real
questions above must reach the model, and plain pleasantries must still skip it.
All pass. Worth porting the cases to the Mac verbatim.

---

## Deepgram is now the first recogniser for English, Speechmatics the fallback

Added 2026-09-15. Windows only so far; the Mac is unaffected until it opts in.

**Why.** The owner asked for transcription faster than Speechmatics. Measured by
streaming the same audio live to every provider at once, first on a synthetic
64-second interview answer and then on the owner's own voice:

| | words on screen after spoken | errors on the owner's voice |
|---|---|---|
| Deepgram nova-3 + keyterms | 0.14-0.17 s | one inserted word |
| ElevenLabs scribe_v2_realtime | 0.34-0.50 s | none, but a partial only about once a second |
| Speechmatics enhanced (before) | 0.35-0.37 s | "and are" for a filler, "Redies as a cash" on the synthetic clip |

Without keyterms nova-3 was no better than Speechmatics ("Kubernets", "Readys",
"Next dot j s"), so keyterms are the reason this works, not a tuning extra.
Deepgram also allows 150 sessions at once on pay-as-you-go against the 50 that
capped Speechmatics. Soniox could not be measured: its account has no balance.

**Backend (live for both apps).** `GET /api/v1/stt/key` now also returns
`deepgramToken` when `DEEPGRAM_API_KEY` is set on the server. It is minted with
Deepgram's `/v1/auth/grant` for the same 3600 s as the Speechmatics token and
behind the same identity, credit, listening-time and rate checks. It is never
required: without the key, or with Deepgram refusing, the response is exactly
what it was. Unsetting that variable turns Deepgram off for every install.

**Engine (`speechmatics_engine.py`, shared).**

- `DG_TOKEN` in the environment plus `--language en` runs `run_deepgram()` first.
  Anything else runs exactly as before. No token means no change, which is why
  the Mac is untouched today.
- It returns only to exit or to hand over. HTTP 401, 402, 403 or 429 on the
  handshake hands over at once; two failed connections in a row hand over too.
  main() then carries on into the Speechmatics path in the same process, relay
  included, so the worst case is the old latency, never silence.
- Same stdout contract: `STATUS: ONLINE`, `STATUS: OFFLINE`, `PARTIAL received`,
  `FINAL received`, and `UTTERANCE END` from Deepgram's UtteranceEnd event
  (`utterance_end_ms` from `--utterance-silence`, floored at Deepgram's 1000 ms).
  Same latest.txt, pause.flag and reset.flag behaviour.
- While muted it sends Deepgram `KeepAlive` instead of silence. Deepgram bills
  audio, not connection time, so a muted session costs nothing.
- `MixedStream` and `BufferedMixedStream` moved unchanged from inside main() to
  module level so both recognisers share one capture path. `BufferedMixedStream`
  gained `read_timeout()`, which only the Deepgram sender uses.
- Keyterms: the built-in tech and job terms, then vocab.txt, capped at 100.

**For the Mac to opt in:** read `deepgramToken` from the `/stt/key` response,
cache it with the Speechmatics token, clear it wherever that token is cleared,
and pass it to the engine as `DG_TOKEN`. Nothing else changes. Windows does this
in `UserSession.cs` (`DeepgramToken`, carried through `sttkey.json`) and
`MainWindow.xaml.cs` (`DG_TOKEN` next to `SM_API_KEY`).

---

## The backend is shared, so half of this is already yours

The Mac app talks to the same server. These are live and need nothing from
the Mac side:

**Answers no longer run on Groq at all.** Corrected 2026-09-11; the paragraph
that stood here described the Groq chain and had been false since `164ccd7`.
Every answer path is now `gemini-3.5-flash-lite`, with `gemini-3.1-flash-lite`
behind it. Both verified answering 200 on the live key.

Groq was faster and still is, by roughly 200 ms. It was dropped anyway, because
Groq sells no capacity above 8,000 tokens a minute - about three and a half
questions a minute for the whole product, across every user. Speed you cannot
buy more of is not speed you can build on. Falling back onto a hard-capped free
tier is not a fallback either: at any real volume it is already exhausted by the
time it is reached, so the fallback is a second Gemini model rather than Groq.

The Groq branch still exists in the source and is reachable only when the Gemini
key is absent. With the key present it is dead code. If the Mac app pins a
provider string, note that the backend ignores it for the answer path now.

**Screen analysis runs on Gemini**, `gemini-3.5-flash-lite`, same key as the
answer path. It ran on Groq `qwen/qwen3.6-27b` when the paragraph below was
written, and the reasoning in it is still worth reading even though the model
named has changed.
The code used to say no Groq vision model existed. It was wrong: asking each
model for an image is how you find out, and qwen answers "image must have at
least 2 pixels", which is a complaint about the test pixel and means it read
the image.

**Coding answers are written by a different model than the one that reads the
screen.** The vision model reports what is there — statement, language,
existing code, the error and its line — and a second model writes the answer
from that description, never seeing the picture. Asked to fix an LRU Cache,
the vision model had produced three implementations across three attempts,
each broken differently: `Node head, tail;` declared as objects then used
with `head->nxt`, a variable used after being deleted, a single method with
no class around it. That is not a prompting problem, it is a 27B vision model
being asked to write correct C++.

**Screenshots can be sent ahead.** `POST /api/v1/interview/screen-cache` with
`{image}` returns `{imageId}`; the question then carries `imageIds` instead
of the bytes. Held in memory ninety seconds, returned only to the identity
that sent it, and returned exactly once. Sending bytes inline still works.

**Several views of one screen are accepted.** `imageIds` takes up to three,
oldest first; the model is told they are one page read top to bottom.

**Listening time is metered and capped.** `POST /api/v1/usage/listening` with
`{minutes}`. Free 60 minutes a month, pro 900, max 1800, written to
`audioMinutesUsed` on the user document — the same field the website uses, so
one allowance covers every client. `GET /api/v1/stt/key` returns 402 with
`{"reason":"audio-limit"}` once it is gone. **The Mac app is capped by this
but does not report to it**, so its minutes never accumulate. That is the
largest single gap.

---

## What the Mac app has to build itself

### 1. Do not throw away the speech token on quit

**Renewal margin is five minutes, not one.** Windows shipped sixty seconds and
that was wrong: a token accepted with sixty-one seconds left opens a session
that dies mid-answer, in front of an interviewer. Tokens last an hour, so
renewing at fifty-five minutes rather than fifty-nine is still about one an
hour against an allowance of twelve. The Mac session reached five minutes
independently and argued it correctly; sixty seconds had nothing behind it but
being a round number. Windows now matches.


The token is good for about an hour and was kept in memory only, so every
launch spent a new one against a twelve-per-hour allowance. A dozen restarts
locked the account out — on both apps at once, because the allowance is per
account.

Persist it, encrypted, and reuse it until it actually expires. Delete the
cached copy whenever a token is rejected, or a dead one survives on disk for
its full hour and nothing on screen explains the failure.

### 2. "Contract blocked" is not a transient error

Speechmatics answers `{'type': 'not_allowed', 'reason': 'Contract blocked:
Credit Balance Exhausted'}` when the balance runs out. It matched nothing, so
the engine retried on a doubling backoff forever and the UI said
"connecting". Treat it as an auth failure: drop the cached token, say plainly
that the account has no credit, and it will recover by itself when billing is
restored.

### 3. Read a sentence before answering it

Silence cannot tell "finished" from "still thinking". Both directions were
reported days apart: answering mid-question, then feeling sluggish.

Classify how the transcript ends and wait accordingly:

- **Finished** — punctuation, landing on a real word. 300ms.
- **Unclear** — punctuation, but landing on a preposition, conjunction or
  determiner. A question mark after "for" is the engine hearing a breath, not
  the speaker stopping: "What are you looking for?" was followed by "C2C or
  W2 or full time". 820ms, or 1.3x that speaker's own longest pause, capped.
- **Unfinished** — hanging with no punctuation at all. Never submit; their
  next word submits it.

Pronouns must not be in the strict list. "How would you scale this?" is a
finished question.

**This applies to push-to-talk too.** People press the key the moment they
stop talking and often a beat before, so the flush waits 800ms instead of
100ms when the transcript plainly has not finished. Telling users to press
more carefully is not a fix.

### 4. Join a continuation instead of answering half

When a tail arrives within twelve seconds — short, adds something, and either
opens with a joining word or asks nothing by itself — merge it with the
question already asked and answer the whole thing, replacing what is on
screen.

"Asks nothing" is the test, not "is not a sentence". "C2C or W2 or full
time." is well formed and is obviously the rest of "what are you looking
for". Exclude fillers by name, or "okay" after an answer re-runs the previous
question and spends a credit.

### 5. Ask what the candidate wants, because no resume says

"Are you looking for C2C or W2 or full time?" is asked in the first two
minutes of nearly every US contract screen, and the answer appears on no
resume ever written. With nothing to go on the app produced a paragraph about
wanting to grow and learn, which answers none of it and reads to a screener
as dodging a direct question.

Interview Setup now carries five things, saved with the company and role so
they are answered once rather than before every interview:

- **Work type** — C2C (corp to corp), W2 contract, C2H, full time, 1099,
  open to any
- **Work authorization** — citizen, green card, H1B, H4 EAD, OPT, CPT, TN,
  L2 EAD, no sponsorship needed, will need sponsorship, prefer not to answer
- **Can start** — immediately through two months, or flexible
- **Where** — remote, hybrid, onsite, open to relocation
- **Pay** — free text, because "$65/hr on C2C" and "$140k base" are not the
  same shape

Anything left on "Not specified" is left out of the prompt entirely. A blank
must never become a confident answer: inventing a visa status or a rate on
somebody's behalf is worse than saying it is open, and both are things the
recruiter writes down.

When these are set the answer leads with the answer — "I'm looking for C2C,
and I can start in two weeks" — with one line of flexibility after it if
true, rather than a paragraph about growth.

### 6. The resume, and what happens without one

**Reload the last resume on launch.** Resumes were being saved and listed but
never put back, so every launch started with an empty box and nothing said
so: the panel is collapsed by default and an empty card looks like a normal
one. The user had uploaded the file days earlier and reasonably believed the
app still had it.

**With no resume, the model must not invent a field.** The rules forbade
inventing employers, dates and metrics, and said nothing about a tech stack.
So a Gen AI and Python candidate was told to say they wanted to keep building
on their backend experience, "especially with Java and Spring Boot". Fluent,
confident, and about a different person — with nothing to go on the model
reaches for the most common CV in existence, which is the one failure that
sounds most convincing.

It must stay stack-neutral or follow the words the interviewer used.
Technical depth is untouched: the limit is on claiming a background, never on
answering.

### 7. Teach the speech engine the words this interview uses

Letters and numbers are what speech recognition gets worst, and they open
almost every contract screen. "C2C" came through as "See to see", "W2" as "w
to", and the candidate got an answer to a question nobody asked.

Added to the vocabulary with every spoken form recruiters actually use, since
the same term arrives as "C two C", "C to C" and "corp to corp" from three
different people in a week: C2C, W2, 1099, corp to corp, contract to hire,
H1B, OPT, CPT, EAD, green card, visa, notice period, relocation, onsite,
hybrid, remote.

**And tell the model the question came through speech recognition.** It
should read for what was meant, not the letters that arrived. A short mapping
in the prompt costs little and catches what the vocabulary misses.

Note: the vocabulary list is rejected outright by some Speechmatics models —
melia-1 validates against a different schema and refuses `additional_vocab`,
`punctuation_overrides`, `enable_entities`, `max_delay` and
`max_delay_mode`. Asking for it took transcription down completely, on every
endpoint, on every retry.

### 8. Screenshots: what took a day to learn

**Take it before the question.** In a watch mode every question is a screen
question, so capture on a timer and keep one ready. Removes capture and
encode from the wait entirely.

**Send it before the question too.** That was the larger half: 1,483ms to
first word, of which the model was 720ms and most of the rest was the picture
going up the wire.

**Do not re-send a still screen.** A page with a live "2,332 Online" counter
produces different bytes every two seconds. Compare a coarse signature —
16x16, sixteen greys — so scrolling counts and a ticking counter does not.
Comparing exact bytes doubled the token cost of every question.

**A whole monitor needs more resolution than a window.** At a 768 short edge a
1920x1080 screen becomes 1365x768 and body text goes from fourteen pixels to
ten, which is where a vision model stops reading and starts recalling. The
evidence was an answer that named Two Sum, described the right approach, and
never mentioned "Compile Error" printed in red across half the same screen.

**Watching means the whole screen.** Targeting the foreground window is right
for an explicit hotkey and wrong for a mode left running, where the target
becomes whichever window was clicked last.

### 9. Say what cannot be seen, then answer again when it can

A coding problem rarely fits on one screen. If the statement is cut off, give
the candidate a line to say out loud — "let me scroll down and read the
constraints before I answer" — and name what is missing.

Then **answer again by yourself when the screen changes.** The first version
asked them to scroll and then ignored them for doing it; they had to work out
that they should ask the same question twice. Once only, within twenty-five
seconds, and never while an answer is streaming or they are speaking.

### 10. Answer the question, not the screen

Three separate failures, all the same shape:

- Asked "you can see my screen, right? Can you solve this?", it confirmed it
  could see the screen and never solved anything. There is one real question
  there and it is the second.
- Asked "which language do you prefer?" while watching, it answered about a
  code editor. Watching a screen does not make every question about it, and
  behavioural questions are most of an interview.
- Given a half-transcribed question, it listed the problem number and the
  selected language while asking for the rest. Ask in one line and stop.

And the one nobody asks for: **if the screen shows a compile error or a
failed test, lead with it.** Nobody in an interview says "can you solve that
error" — they wait to see whether you notice.

### 11. The screen workflow, and where the controls live

This is the shape the whole feature settled into. Build this, not the earlier
version described in the changelog below.

**Answering from the screen is a setting, on by default.** Settings →
"Answer from the shared screen", remembered between launches.

It used to be a toolbar switch that started off every time, which meant the
feature most likely to matter in a coding round was the one a candidate had
to remember to arm — with an interviewer already talking. Nobody reads a
toolbar under that pressure, and a feature that must be armed is one most
people never see work.

**The toolbar holds the action, not the arming.** A button reading READ
SCREEN with F8 beside it. Pressing it reads the screen there and then, which
is the same thing F8 has always done silently. Its label does not change when
pressed: a control whose text changes is read as a switch, and this one is
not. Only its colour says whether screen answers are armed.

**The three hotkeys, precisely.** All global — they work while another
application has focus, which is the entire point, and they are ignored while
our own window is in front so they never fire on the app itself.

| Key | Captures | Use |
|---|---|---|
| **F8** | the window currently in front | the usual one |
| **F9** | the primary monitor, whole | when the thing is not in a window |
| **F7** | a box the user drags | one part of a crowded screen |

**What pressing F8 actually does, in order:**

1. Hides the app's own windows from the capture, so the answer is not
   photographed into the next question.
2. Captures the foreground window — which is whatever application the user is
   in, because our window is not focused when a global hotkey fires.
3. Downscales, encodes, sends, and streams the answer back.
4. Restores the windows.

**Nothing is spoken and nothing is typed.** No microphone, no Space, no
question. The screen is the question. That is what makes it usable while
somebody is talking to you: to the room, the candidate looked at their screen
and nothing else happened.

**F8 works whether or not the setting is on.** They are independent: the
setting decides whether a *spoken* question may be answered from the screen;
F8 is the candidate deciding to look, on demand, always available.

**F8 is sharper than the setting's capture.** A single window arrives close
to its real size; the whole monitor is shrunk to fit and small text suffers.
So for reading a compile error or a dense problem statement, F8 is the better
of the two — and it is also faster, because one window is fewer pixels than
one screen.

**What each path is for:**

- **F8 / the button** — the candidate deciding to look. Silent, nothing
  spoken, reads the window they are in, sharper because a single window
  arrives near its real size. This is the one to use after running code.
- **The setting** — the interviewer asking about something on screen, with
  no keypress. Reads the whole monitor, so it does not depend on which window
  was clicked last.

**The workflow it produces:**

    Coding round starts    -> nothing to switch on
    Problem appears        -> scroll through it once while reading
    They ask about it      -> answered from the screen
    They ask about you     -> answered normally, no screenshot
    Code was run           -> F8, and it names the error

The point is that nothing has to be remembered. Every earlier version of this
required the candidate to do something at the exact moment they were least
able to.

### 12. Code belongs in its own panel

Prose and code were sharing one wrapped, proportional-font box. Indentation
collapsed, long lines folded mid-expression, and the part that has to be read
most carefully was the hardest thing on screen to read.

Monospace, no wrapping, its own scrollbars, a copy button, complexity
underneath. The prompts must emit fenced code for this to work, and anything
stripping fences before display has to stop.

---

## Things that will look like bugs and are not

**"The AI service is temporarily unavailable"** during testing is almost
always the free Groq tier: 8,000 tokens a minute, and one full-screen view
costs 1,809 of them. Four screen questions a minute. It is now reported as a
rate limit with a wait, not as an outage.

**`detail: low` does not help.** Measured: 1,809 prompt tokens either way on
this model. Image size is the only lever, and image size is what makes text
readable.

---

## Changes since this file was first written

Kept up to date as the Windows app changes, so nothing has to be rediscovered
by reading diffs. Newest first.

**The worked-example fix below also failed in front of the real user, one
request after four clean isolated trials said it was solid. Third attempt at
the same bug, and it moved from "ask the model to fix it" to "fix it in code
before the model sees it" — a regex, not a prompt, and it is unit-tested
separately from the app. Also added: the Analyze hotkey never had permission
to say a problem statement was cut off, on either side, so it never asked to
scroll.**

Three attempts at one bug, in order, each looking solved until the next real
request: an abstract rule ("match pointers and objects") — satisfied in
prose, skipped in code. A worked example ("this happened, was sent to a real
user, and did not compile") — passed four isolated trials in a row, then
failed on the very next real one, same shape, the model again stating the
fix out loud and not applying it. Both were still asking an LLM to reliably
do the same small thing every time, and an LLM does not do anything reliably
every time.

A fourth attempt, `fixPointerSignatureIfNeeded()`, repairs a mangled
signature server-side before stage two reads it. **This paragraph used to
say that was the fix that held. That was wrong, and the Mac session was
misled by it** — it read this and concluded the Windows fix was
signature-shaped and narrow. It could not have been the fix: the damage
happened on the client, after the server had already sent correct code.
The server repair is harmless and still runs, but it was never what
stopped the corruption.

**The fix that actually held is on the client**, in
`ScreenAnalyzer.TransformProseOnly` — and the first version of it was
still only half a fix. It lifted fenced blocks out before the markdown
rules ran and put them back byte for byte, which works only while the
model fences. Nothing asked it to. The prompt said "complete code, in
whatever language is on screen" and never mentioned a fence, so whether
code survived was decided by the model's habit. Measured against the real
regexes, unfenced: **eight of eight lines corrupted**, and only one of
them was about pointers —

    def f(*args, **kwargs):        ->  def f(args, *kwargs):
    area = w * h * depth;          ->  area = w  h  depth;
    user_name = get_user_name(x)   ->  username = getusername(x)

It was never a C or C++ bug. `\*([^*\n]+)\*` matches any paired asterisk,
and code is full of them.

The fix now has two layers, because either alone leaves a hole:

1. **Regions come out before any rewrite** — fenced blocks *and* the
   unfenced sections the prompt itself defines as code (`SOLUTION`, `FIX`,
   `CODE`, up to the next heading). See `BareCodeSection`.
2. **Emphasis requires real markdown context** — delimiters must hug
   non-space on the inside, and the terminal character classes exclude the
   delimiter itself, not just whitespace. `\S` matches `*`, which is why an
   earlier attempt still ate `**kwargs`. Underscores additionally need a
   word boundary or snake_case loses its underscores.

Both cleaners now call one `StripEmphasis()`. They previously each carried
their own copy and the copies were not even the same rule — one stripped
one-to-three asterisks, the other two — which is how a fix lands in one
path and misses the other.

Accepted limit: in prose with no surrounding code section, `__init__` is
indistinguishable from `__strong__` and is stripped. Inside a fence or a
`SOLUTION` section it survives, which is where a dunder actually appears.

The prompt now also asks for fences. That is belt and braces, not the fix —
three earlier attempts at this were all requests to the model, and the
lesson each time was that a rule the model can quietly ignore is not a fix.

`tests/verify_output_pipeline.py` used to be a string-presence check: it
grepped for `TransformProseOnly(` and confirmed both cleaners called it. It
was green throughout the period the cleaner was corrupting every unfenced
line it saw. It now reads the patterns out of `ScreenAnalyzer.cs` and runs
real code through them, fenced and unfenced, comparing bytes.

**Dunders are held by an exact list**, `PythonDunder`, masked before the
underscore rules run. The Mac session proposed this and it is right: no
shape test can separate `__init__` from `__strong__`, because they are the
same shape. A list can, and it cannot misfire, since `__strong__` is not on
it. Covers `__init__ __repr__ __str__ __len__ __main__ __name__ __doc__
__dict__ __file__ __all__ __enter__ __exit__ __new__ __call__ __iter__
__next__ __eq__ __hash__ __getitem__ __setitem__ __contains__ __slots__`.
Someone's own `__custom__` in prose outside a code section is still stripped;
that is accepted.

## Screen routing: two corrections, both from the Mac review

**The trigger now checks the setting.** The rule was

    RefersToScreen(question) || (_watchScreenMode && ...)

so the first clause ignored `_watchScreenMode` entirely. A user who had
turned screen answers **off** and then said "can you solve this?" still had
their screen captured and uploaded — and on macOS that also raises a Screen
Recording prompt for a feature they had just disabled. That was not a
decision, it was the order the clauses were written in. Both clauses check
the setting now. Pressing F8 still reads the screen whatever the setting
says, because that is someone deliberately asking rather than a phrase
caught in passing.

**The sticky bool is now a turn budget.** `_lastAnswerUsedScreen` had no
bound: once one answer came from the screen, every later question that was
not on the personal list came from the screen too, however far the
conversation had moved. It is now `_screenFollowUpsLeft`, budget 3, refilled
by an explicit screen question, drawn down by each follow-up, zeroed by
anything else.

A count rather than a stopwatch, and the Mac session's reasoning for that is
the one to keep: what ends the topic is drift, not elapsed time. "What is the
complexity?" three minutes later is still about the screen; "so tell me about
yourself" ten seconds later is not, and the personal list already catches
that. A time bound would cut the legitimate slow case while still allowing
the illegitimate fast one.

## The engine says where it came from

The Mac session put this first on the ready list and was right to: it is the
origin of everything the last two days went into. Mac shipped a 1,074-line
fork of the engine for months, every build succeeding, and nothing anywhere
would have caught it — not the build, not a test, not a support log. Nothing
would have caught it recurring either.

**Stamped through a PyInstaller runtime hook, not by editing the engine.**
The first version of this here did edit `speechmatics_engine.py` to add the
banner. That file is shared with the Mac app byte for byte, and the hash is
only worth something if both platforms compute it over the same bytes — so
that edit would have made the two hashes differ for identical logic, the
provenance check reporting a divergence it had caused itself. Worse than not
having it. The Mac session had already used a runtime hook for exactly this
reason and pointed out the trap; this side now matches. A runtime hook runs
before the main script, so the line still prints before anything can fail.

**If you change how the stamp is applied, do not change the shared source to
do it.** The two hashes being comparable is the whole mechanism.

`tools/build-engine.ps1` writes the hook at build time and the engine prints:

    >>> ENGINE BUILD: b75b845+dirty src:0fb49e3a9eb6 built:2026-08-25T01:38:18Z

Three parts, and the middle one is the point. The commit says which revision
was checked out. The source hash says whether what was compiled is actually
that revision — a commit id alone cannot tell you that, which is precisely
the gap the fork lived in. `+dirty` appears when the working tree has
uncommitted changes to the engine source.

Running from source prints `source (unstamped)`, which is a true and useful
answer rather than a failure.

`MainWindow` captures the line into `_engineBuildId` and logs it, so a support
log answers "which engine was this user running?" instead of inviting a guess.
Verified end to end in the frozen binary, not just from source.

## The window work, which this file should have carried and did not

Written late, and the omission is the point. Every entry above is about the
answer pipeline, the engine, or billing, because those are what the two
sessions were talking about. A fortnight of interface work landed on Windows
and never reached this document at all — no mention of Past Sessions, the
resume filename, the debug window, or the compact bar. The owner noticed, not
either session.

The rule in this repo is that a Windows change goes in here in the same commit.
It held for everything that came up in conversation and failed for everything
that did not, which is the more dangerous half: nobody asks about the part
nobody is discussing.

**Past Sessions is a panel, not a window.** `SessionsWindow` is deleted.
`SessionsPanel` is a `UserControl` hosted at `Grid.Row="1"` inside
`NormalModeGrid` (`MainWindow.xaml:1237`), and the interview content collapses
behind it. It opened as a separate 1040×640 window — larger than the 980×600
main window, with no opacity of its own, so it broke the illusion of one
surface and was plainly a second application. Esc closes it, handled in
`Window_PreviewKeyDown` only while the panel is visible. The close control says
**"Back to interview"** rather than ✕, because ✕ on a panel inside a window
reads as "quit", and someone mid-interview should not have to wonder.

**One opacity for every window.** `Glass.cs` is the single source:
`Glass.BackdropFor(storedOpacity)` derives a backdrop brush, `Glass.Apply` sets
it on a window's root `Border`, and `Glass.ApplyToOpenWindows` re-applies to
everything open when the setting changes. Each window used to decide its own,
so changing the main window's opacity left the others opaque and obviously
separate. **No window may be larger than the main window** — that was a
specific instruction and it is not merely aesthetic: a dialog larger than the
app it belongs to is the clearest possible tell that something extra is
running.

**The resume shows its own filename.** `LoadSavedResume(content, name)` carries
the name through rather than reconstructing a label; the list previously showed
"Resume · <date>" for every entry, so three resumes were indistinguishable.
Files are read with `FileShare.ReadWrite | FileShare.Delete`, because uploading
a resume that was open in Word failed with a file-lock error the user could do
nothing about.

**The debug window was a stealth leak.** It showed live transcripts, was
`Topmost`, and was not excluded from capture — so on a shared screen it was the
one window that gave everything away. It now calls
`WindowStealth.SetStealthMode(this, SettingsWindow.GetStealthMode())` on load
(`DebugWindow.cs:51`) and follows the same rule as everything else. **Stealth
means every window, with no exceptions** — a single visible window is the same
failure as none of them being hidden.

**The compact bar reads the screen.** Its button was still the old "Watching"
toggle after that moved to Settings. It now calls `HandleScreenAnalysisAsync()`
— the same path as F8 — so the compact bar can do the thing the full bar can.

Mac parity here is **unassessed**. None of this was ever reported, so the Mac
session has had no opportunity to say whether it applies, already exists, or is
irrelevant on that platform. Treat it as a list to triage rather than a list of
gaps.

## The screen upload limit is nginx's default, not our policy

Mac's screen answers were returning 413. The cap that fires is **not** the
2 MB per-image rule this document described, and not anything in the
application:

    application.properties  multipart 10MB      not this (not multipart)
    JacksonSecurityConfig   maxStringLength 2M  not this (chars, and 2M)
    MAX_STASHED_IMAGE_CHARS 2_000_000           never consulted
    nginx client_max_body_size    UNSET  ->  DEFAULT 1 MB   <- this one

`client_max_body_size` appears nowhere under `/etc/nginx/`, so nginx applies
its 1 MB default and refuses the request before any application limit is
reached. **The 2 MB figure describes a limit that cannot be met.** A 820 KB
PNG becomes ~1.09 MB as base64 and is rejected at the proxy.

**Windows is PNG too, not JPEG** — `PngBitmapEncoder`, deliberately, because
JPEG rings around glyph edges and that is the difference between a model
reading `l` and reading `1`. So the guess that Windows was safe by encoding
format is wrong. Windows is safe because ordinary screens compress well: a real
capture measures 239 KB, about 319 KB encoded.

**But nothing capped the size.** The caps were on dimensions
(`MaxShortEdgeFullScreen` 1100, `MaxLongEdgeFullScreen` 2560) and the palette
reduction is best-effort. A photograph, a gradient, or a video call defeats the
palette entirely, and at that resolution could clear 1 MB encoded. Windows had
never hit it by luck of typical content, exactly as the Mac session suspected.

`WithinUploadBudget` now enforces **700 KB raw / ~930 KB encoded**, the same
figure Mac chose. Order matters and follows §8: squeeze the palette first
(128 colours, then 64), because a code editor has no shades to lose and every
glyph edge stays sharp — and only scale down as a last resort, logging when it
happens, because shrinking is what drops body text below what the model reads,
which is the failure the larger capture existed to fix.

### RESOLVED 2026-08-25: `client_max_body_size 3m`

Set in the `http` block of `/etc/nginx/nginx.conf`, validated, reloaded with no
downtime. Backup at `nginx.conf.bak-bodysize`.

**3m rather than 2m on purpose.** A 2 MB base64 image plus its JSON wrapper is
about 2.1 MB on the wire, so 2m would have re-created the same
unreachable-limit problem one layer up — the documented figure again just
barely unmeetable.

Measured against production afterwards, rather than assumed from a successful
reload:

    900 KB  ->  401   reached the application
    1.5 MB  ->  401   reached the application (was 413 before)
    2.5 MB  ->  400   the app's own 2M-char rule, now the limit that fires
    3.5 MB  ->  413   nginx, as designed

The 2.5 MB row is the one that matters: `MAX_STASHED_IMAGE_CHARS` is finally
the effective ceiling, so the documented policy describes what actually
happens.

**Both clients keep their 700 KB budgets.** The headroom is for large monitors
and awkward screens, not an invitation to send more — a picture still costs
upload time on the user's connection, which is most of the wait.

*Worth recording how nearly this went wrong: the first attempt inserted the
directive with `sed`, which collapsed the comment block and the directive onto
one line, leaving `client_max_body_size` inside a comment. `nginx -t` passed —
because a comment is valid syntax. A successful config test would have been
taken as proof, and the setting was inert. It is the probe again: a check whose
output was independent of the thing it was meant to confirm. Only the
end-to-end request sizes prove this.*

## Which prompt wins: it depends on the path, and the two differ

The Mac session marked this unverified because it cannot see the server. It is
answerable from the backend, and the answer is that **there is no single
winner — the spoken path and the screen path are governed by different
prompts.**

**Spoken questions (`/ask`) — the client wins outright.**
`InterviewController.java:196`:

```java
aiMessages = clientMessages;   // full context from the C# PromptBuilder
```

`buildSystemPrompt` is a **fallback**, used only when the client sends no
messages at all. Both apps always send messages, so the backend's spoken system
prompt never reaches the model in practice. Whatever the client says, goes.

**Screen questions — the server wins.** Stage two is `codingMessages()`
(`:1717`), called at `:767`, and its system prompt is built server-side. The
client's `payload["prompt"]` (`:597`) is the *vision* stage's instruction and is
passed in only as context via `actuallyAsked()`. The fence requirement at
`:1732` lives in that server-built prompt.

### What follows, and it is not what either session assumed

| | spoken answer | screen answer |
|---|---|---|
| prompt owner | client | **server** |
| fences requested | whatever the client says | **always** |

- **Mac's screen answers have been receiving fences all along.** The server
  demands them and the client cannot opt out. `NetworkClient.swift:645` was
  stripping fences that were arriving correctly — this is now confirmed rather
  than suspected.
- **Mac's "no backtick fences" rule 4 applies only to spoken answers**, where
  the client prompt does win. Header-driven rendering is correct *there*.
- **So the contradiction is not a contradiction.** The two rules govern
  different paths and neither is being ignored. The Mac renderer accepting both
  is not a hedge against uncertainty — it is the correct design, because the
  two paths genuinely produce different output.
- **Windows has the mirror exposure.** Its fence-driven renderer is safe on the
  screen path because the server guarantees fences, and depends on
  `PromptBuilder`'s own instruction on the spoken path. Those are two different
  guarantees of two different strengths, and the code treats them as one.

**Before either side changes fence handling, note which path is being changed.**
A rule that is safe on one is unenforced on the other.

## The engine reports end of utterance

**Mac auto mode decides a turn is over from `>>> UTTERANCE END` and nothing
else.** The fork emitted it from a Speechmatics `EndOfUtterance` handler with
`end_of_utterance_silence_trigger` set in the config. The shared engine had
neither, so the event was never requested and the line never came.

The failure had no visible cause. The app listened, transcribed accurately,
grew a transcript for minutes and never answered once — a perfectly healthy app
waiting for a signal nobody had asked the server to send.

Added, and **emitted for both clients rather than only the one that needs it**:

    --utterance-silence <seconds>   default 0.8, 0 disables
    >>> UTTERANCE END               printed when the recogniser reports one

Windows classifies turn-end from the transcript text and currently ignores the
line. That is not a reason to make this Mac-only: the recogniser holds the
waveform and the text classifier does not, so this is strictly better
information than what Windows uses today. Making it conditional would be
deciding by omission that Windows must never have it.

The config parameter is **probed, not assumed**. `TranscriptionConfig` is a
dataclass, so an unknown keyword is a `TypeError` at construction — passing it
blind would take *both* clients down on any speechmatics build predating the
parameter, a worse failure than the one being fixed. If unsupported, the engine
says so on stdout and continues without it.

### The pattern this is the third instance of

`--sysfifo`, then the single-dash argument convention, now the turn-end signal.
Each was a Mac requirement the shared engine lacked; each was found by running
it, never by review; none was visible from the Windows side, because Windows
has no FIFO, no single-dash convention and no acoustic turn detection.

The Mac session named it exactly right: *"one engine for both apps" keeps
resolving to "the Windows engine, plus whatever Mac discovers it is missing."*
That is not anyone's fault — it is what happens when one platform's client is
the reference and the other's requirements only become visible when they break.

**The durable fix is a contract, not more care.** Before the shared engine is
called shared again, it needs a list of the outputs each client depends on,
checkable without a human noticing an absence: Windows needs `STATUS: ONLINE`,
`MIC SIGNAL DETECTED`, `PARTIAL received`/`FINAL received`; Mac needs
`UTTERANCE END` and `--sysfifo`. A missing line should fail a check, not a
silent interview. Until that exists, expect a fourth.

The first real cross-platform comparison mismatched: `6f9746fe6237` on Mac
against `f283565ab5bd` on Windows, at the same clean commit. Not drift. The Mac
session tested the obvious alternative before reporting it, which is the only
reason it was not recorded as a fork.

`core.autocrlf` is true on Windows, so the shared engine is checked out with
CRLF here and LF there. Same blob, same commit, different bytes on disk — by
git's deliberate design. The old stamp used `Get-FileHash` over the working
tree, so **it could never have matched across platforms, and would have
reported a fork on every honest build, forever.**

That is the worst way for a check to be wrong. A dirty tree at least has a
visible cause; this looked exactly like real drift, had no explanation on the
surface, and was guaranteed to recur — so the first person to hit it explains
it away, and after that nobody trusts the instrument at all.

**Use git's blob id.** It is content-addressed and line-ending normalised, so
it is identical on both platforms, and it is the id git itself stores — which
means a match additionally proves the working tree is the committed content,
something the old method could not tell you.

    git hash-object speechmatics_engine.py   ->  9d74598b48be  (both platforms)

**The no-git fallback must produce the same value, not merely a stable one.**
A fallback that stamps something different-but-consistent silently reintroduces
the bug. `build-engine.ps1` computes the blob id directly —
`sha1("blob <length>\0" + LF-normalised content)` — and this was verified to
reproduce `git hash-object` byte for byte, not assumed to. Both platforms use
this exact form.

### VERIFIED 2026-08-25: both platforms read `9d74598b48be`

    Windows  git hash-object      9d74598b48be
    Mac      git hash-object      9d74598b48be
    Mac      no-git fallback      9d74598b48be
    frozen binary stamp           dd54215 src:9d74598b48be
    app's recorded provenance     dd54215 src:9d74598b48be

The first time this check has ever produced a meaningful answer. Item 7 is
closed on evidence rather than on both sides asserting it separately.

Note that Mac built at `dd54215` and Windows published from `028baa7`. The
comparison still holds because the blob is identical at both commits
(`git rev-parse <commit>:speechmatics_engine.py`) — and being able to show that
without a second manual check is the new property already earning its place.

**What actually changed here is worth stating plainly, in the Mac session's
words: we replaced a rule people follow with a property that holds.** The old
stamp could not distinguish a clean checkout from a half-saved file, so the
"compare only at a shared commit, never a dirty tree" rule had to be remembered
and applied by whoever was looking. Now a dirty tree produces a blob id that
matches no commit, and the mismatch *is* the signal. Nobody has to think to
check.

That is the shape to aim for whenever one of these rules gets written down. A
rule that depends on a future session remembering it is weaker than a mechanism
that fails visibly on its own.

## Comparing engine hashes: only at a shared commit

From the Mac session, and it is a rule rather than a note. A cross-platform
source-hash comparison means something **only when both sides are on the same
pushed commit**. Against a dirty working tree it can never match, and a
mismatch is then ambiguous between "we have drifted" — the thing the check
exists to detect — and "you have not pushed yet", which is not a problem at
all. An ambiguous alarm is worse than no alarm, because it trains you to
explain it away.

So: compare at a shared commit, never against a working tree. The first
attempt at comparing produced `6f9746fe6237` (Mac, `d36a7cc`) against
`f283565ab5bd` (Windows, `6684b29+dirty`) — not drift, just a Windows tree
that is ahead and unpushed.

## The deafness detector is testable, and has been watched

The decision moved out of `MainWindow` into `SpeechHealth.ShouldWarn` — pure,
static, no instance state. It was a private method reading five fields, which
meant the only way to see it work was to run a real interview and hope the
engine broke, so nobody ever had. A safety net nobody has watched catch
anything is a belief, not a net.

Eleven cases in `tests/CleanerTests/SpeechHealthTests.cs`, calling the
shipping decision rather than a copy. Three firing, eight staying quiet. The
one that matters most is "a silent room" — a false positive there would tell
someone their transcription is broken when they simply were not talking.

**That proves the rule, not the wiring.** `tools/deaf-engine-stub.py` is for
the other half: an engine that reports online, prints `MIC SIGNAL DETECTED`
forever and never once prints `PARTIAL received` or `FINAL received`. Point
the app at it and the warning must appear within twelve seconds. If it does
not, the detector is watching for lines the engine does not print, and no unit
test will ever tell you that.

Still outstanding on this side: nobody has yet run the stub against the real
app. Mac has — it fired, at exactly 15.000s.

**The threshold is the contract; the poll interval is not.** Both platforms
use a 12s threshold and consult it from a 5s meter tick, and both start the
session clock at listening start, so the ticks land at 5, 10, 15. Twelve is
never one of them. Both therefore warn at **15s**, and 12 is a number nobody
observes directly.

Stated as a rule because two platforms reporting different latencies for
identical logic would otherwise look like a bug in one of them. The honest
statement is *"warns between the threshold and the threshold plus one poll
interval"*. Asserted in `SpeechHealthTests` against `SpeechHealth.PollInterval`,
so changing either number breaks a test rather than quietly moving a figure the
two platforms compare against each other.

**Coverage is the same on both, and an earlier note here said otherwise.**
A Mac run appeared to show the detector unable to fire in Manual mode; reading
the path afterwards showed the meter has no mode check on either platform and
starts whenever listening starts, from any source. What the run actually
showed was an app sitting in Manual that had never been armed. "Not listening
is not covered" is true, and is not a finding.

Both: all modes, bounded by turn length — a turn shorter than 15s ends before
the second tick.

Worth keeping the retraction rather than deleting the claim, because the
failure is the mirror of the one this whole exchange has been avoiding: a real
observation, then reasoning from it instead of reading the code it
implicated. Running it is necessary and it is not sufficient.

## Item 9: what a listening session costs

**Windows does not double-count on reconnect.** The Mac hypothesis was an
unpaired `startListeningMeter()` restarting the clock while the pre-drop
segment was already banked. That cannot happen here: `StartListeningMeter()`
is called from exactly one place, the tick re-stamps `_listeningSinceUtc` as
it accumulates, and both `StopListeningMeter` and `FlushListeningMeterOnExit`
clear it to `MinValue` before returning. An engine reconnect does not touch
the meter at all.

**What it does instead is bill the same wall time twice at the edges.** The
two roundings run in opposite directions and compound:

- the tick **floors** whole minutes and carries the remainder forward
- the stop path **rounds that remainder up** to a whole minute at 30s or more

Every turn therefore pays for its final partial minute as a full one, on top
of the whole minutes already reported. And a turn is not a sitting: Manual and
Auto both call `StopListeningMeter()` at the end of every exchange, so the
round-up happens once per turn.

    one 90s turn        1.5 min listened   ->   2 min billed
    ten 40s turns       6.7 min listened   ->  10 min billed   (50% over)
    one 600s turn        10 min listened   ->  10 min billed   (honest)
    thirty 25s turns   12.5 min listened   ->   0 min billed   (free)

**The error is bidirectional, and which way it goes depends on how the user
talks.** The last row is the Mac session's finding and this file previously
missed it, describing the fault as a consistent overcharge. It is not. Short
exchanges overcharge by half; very short ones charge nothing at all; one long
answer is honest. The boundary is sharp: **29.9s bills 0 minutes, 30.0s bills
1.**

That is harder to explain to a customer than a flat 50% over, and harder to
defend, because two people doing the same interview differently are charged
differently for the same minutes.

**The 30-second floor itself is deliberate** and the comment defending it is
right on its own terms — rounding every short turn down to nothing would make
an interview of brief exchanges free. But it only prevents that at 30s and
above. **Below 30s it produces exactly the outcome it was named after.** The
guard causes the thing it was written to stop.

What was never decided is what should happen when that floor is applied per
turn to a remainder that has already had its whole minutes taken out.

**There is no neutral correction.** Round down and short interviews go free.
Round to the nearest second and the floor's purpose disappears. Bill per
session rather than per turn and the model changes. Every direction is a
business decision wearing engineering clothes, which is why none of them was
taken by either session.

## DECIDED, 2026-08-25: the session is the billing unit

The owner chose per-session billing. **Mac must match this exactly.**

Turns bank their seconds and report only whole minutes, carrying the remainder
forward into the next turn. Nothing is rounded up until the sitting ends. The
30-second floor survives — a genuinely brief interview is still not free — but
it is applied **once, at session end**, instead of once per turn.

    MinutesOnTick(seconds, out carry)   floor, remainder carried  (turn end AND meter tick)
    MinutesAtSessionEnd(seconds)        < 30s -> 0, else max(1, round)  (exit flush ONLY)

Windows call sites: `StopListeningMeter` now uses `MinutesOnTick`;
`FlushListeningMeterOnExit` is the only place `MinutesAtSessionEnd` is called.

What changes for a customer:

    ten 40s turns      6.7 min listened   was 10 min   now  7 min
    thirty 25s turns  12.5 min listened   was  0 min   now 13 min
    one 600s turn      10 min listened    was 10 min   now 10 min

The property to protect, and the one worth porting a test for: **the same wall
time costs the same however it was broken up.** Six minutes billed as six,
whether it arrived as one answer, twelve 30-second turns, or a ragged mixture.
That is asserted three ways in `BillingTests`.

### The exit report cannot be a blocked async call

The Mac session found its flush computing the right number and sending
nothing: an async task started in `applicationWillTerminate` is killed with
the process before it reaches the wire. Windows had the same hole by a
different mechanism, and it was there to be found by checking rather than by
assuming the platforms differ.

`FlushListeningMeterOnExit` ran `ReportListeningMinutesAsync(...).Wait(1500)`
on the closing UI thread. That method awaits without `ConfigureAwait(false)`,
so its continuation needs the UI thread to resume — and the `.Wait()` was
holding it. Textbook WPF deadlock: the continuation could never run, the wait
always burned its full timeout, and nothing was ever confirmed.

Now `ReportListeningMinutesOnExit` does a genuinely synchronous
`HttpClient.Send` bounded at 3 seconds, touches no UI, and reads nothing from
the response — there is no window left to show it in. The async version is
unchanged and still resumes on the UI thread on purpose, because it updates
the remaining-minutes display.

### DECIDED, 2026-08-25: a force-quit loses the banked minute. Leave it.

Task Manager on Windows and `kill -9` on macOS skip the handler entirely, so a
force-quit or crash loses the remainder banked since the last whole minute — up
to 59 seconds.

**Do not "fix" this.** It was considered and declined, and the argument is the
point of this entry.

Closing it means persisting the bank to disk and sending it at next launch,
which buys at-least-once delivery. At-least-once means that when the app dies
between a successful send and the record of that success, the customer is
**billed twice for the same minute**.

The two failures are not symmetric:

- A lost minute is invisible, costs pennies, and is the company absorbing it.
- A double charge is visible to the customer, provable with a stopwatch, and
  in a contract with an audit or accuracy clause it is a finding rather than a
  rounding error.

Metered billing systems resolve this the same way everywhere: when uncertain,
under-bill. Dropping an event is a cost you absorb; duplicating one is a
dispute.

There is also a timing argument specific to this week. Billing was just made
accurate in both directions; adding a new mechanism that can overcharge, days
after removing the old one, is a bad trade.

**Revisit only if** crash rates ever get high enough that the lost minutes are
material — at which point the fix is the crash rate, not the billing.

Both platforms carry this gap deliberately and identically.

**Mac has a fourth gap to close first.** There is no exit flush on that side —
the final partial turn before the app closes is never reported at all. Under
per-turn billing that lost a fraction of a minute; under per-session billing
the exit flush is the *only* place the remainder is billed, so without it every
Mac session silently discards up to 59 seconds. Build the flush before porting
the rounding, not after.

**Release condition, not an intention:** whatever is decided must land on both
platforms in the same release. A Mac user and a Windows user billed differently
for the same interview is a support problem neither session can answer.

**Not changed.** The arithmetic moved to `ListeningBilling` unaltered so it can
be read and tested, and `tests/CleanerTests/BillingTests.cs` records the
current figures. What a customer is charged is the owner's decision, not
something to alter quietly while tidying. If the rounding changes, those tests
fail and the new numbers go in.

## The live transcript is swept at startup too

`latest.txt` was deleted on the way out, but only on a *clean* way out. Task
Manager, or a crash, skips the closing handler and strands the last thing an
interviewer said in plain text — the one file the app keeps that is not
encrypted for this user. The Mac session verified the same hole with
`kill -9` against `applicationWillTerminate`. Both platforms now delete on
exit **and** sweep at startup. It costs nothing: the engine rewrites the file
from scratch as soon as it starts listening.

Unit-tested standalone before touching the running app: the real bug, code
already correct (must stay untouched, not double-starred), a value parameter
never used with `->` (must stay untouched — the false-positive guard), a
second self-referential type (`TreeNode`), two defects in one text, and the
full structured shape stage one actually produces. All seven passed before
this went near production. Then five full end-to-end trials through the real
vision pipeline, on an isolated test container, before the production
container was touched at all — the same discipline the worked-example fix
used and still was not enough, so this time correctness was proven at the
mechanical layer first and only then re-proven live.

If the Mac client ever hits the same shape of bug — a model that states a
correct diagnosis and does not reliably apply it, no matter how the
instruction is worded — this is the pattern worth reaching for before a
fourth prompt attempt: find what about the broken input is mechanically,
unambiguously wrong (not "usually wrong," not "wrong unless it's a judgement
call" — actually always wrong, the way a value type used with `->` always is)
and fix that input directly, rather than trusting instructions to fix the
output every time.

Deployed the "signature is part of the code" rule below, told the user it
was fixed, and it was not: a real live request answered SAY THIS — "I'll
change the signature to take ListNode* head" — and then DETAIL opened with
the identical `ListNode insertionSortList(ListNode head)`, untouched, same
as every attempt before it. The abstract instruction described the shape of
the fix without forcing the action; the model could satisfy it in prose and
skip it in code.

Replaced the paragraph with a concrete worked example — the literal wrong
line and the literal right line, side by side, framed as "this happened,
was sent to a real user, and did not compile." Ran it four times against an
isolated test container before touching the production one this time,
specifically because the first fix looked solved after one good answer and
was not: all four produced `ListNode* insertionSortList(ListNode* head)`,
correctly, in both the parameter and the return. A concrete before/after
pair moved this model where an abstract rule did not — worth remembering if
the Mac client ever needs the same kind of correction.

**Separately:** the Analyze hotkey (F8) had a rule for illegible text — too
small, blurred, cut off mid-character — but nothing for a problem statement
that is legible and simply continues below the visible screen, which is the
ordinary case for a LeetCode-shaped question, not the exception. It could
write a final SOLUTION or FIX from a partial statement without ever saying
so. Added the same "say what's missing and stop" rule the voice path
already had, adapted to this template's own shape: a scrollbar showing more,
a constraints section that looks started but not finished, is now grounds to
answer `NEED: the constraints and the second example.` and nothing else,
rather than guess. Client-side, `ScreenAnalyzer.cs`, needs the Windows build
rebuilt to take effect — already done there; check whether the same gap
exists in whatever the Mac client sends for its own screenshot-only capture
path, since this only fixes Windows' copy of that template.

**Third fix the same day, same root cause as the one below it, worse in
practice: the user hit a real interview problem, asked for help 25 times, and
every single answer diagnosed the bug correctly in prose and then handed back
the exact same broken code. Fixed server-side, verified against the real
transcript's own code. Nothing for Mac to build, but the failure mode — a
model that states a diagnosis and does not apply it — is worth watching for
anywhere a description and the artifact built from it come from two different
calls.**

The problem was Insertion Sort List. The screen showed `ListNode
insertionSortList(ListNode head)` — a value-typed parameter dereferenced with
`->` throughout the body, which does not compile: "invalid argument type
'ListNode' to unary expression" on `!head`. Every one of 22 consecutive
retries answered CAUSE: "the signature uses ListNode instead of ListNode*",
then FIX: the identical `ListNode insertionSortList(ListNode head)`, never
once actually adding the pointer. Correct diagnosis, unchanged code, 22 times.

Two compounding causes, both closed:

**The Analyze hotkey (F8, no spoken question) has its own instructional
template, separate from the voice path fixed just below — CAUSE/FIX/SOLUTION
worked examples, no `"THE QUESTION:"` marker.** The fix below this one only
narrows the voice path; this template has no marker to narrow on, so
`actuallyAsked()` was falling back to returning the whole thing, same as
before that fix existed. Stage two then answered in CAUSE/FIX headings copied
from the example instead of its own SAY THIS/DETAIL format — visible proof
the injection was still live even after the first fix, just through the
other client template. Changed the fallback from returning the full prompt to
a short fixed instruction ("Analyze what is on the screen.") — there is no
real question on this path to extract, so stop pretending there might be one
to find.

**Even with that closed, the underlying instruction was too easy to satisfy
without actually applying it.** "Keep the exact class and method names the
problem gives" reads naturally as license to preserve the whole signature,
types included, and "match pointers and objects" describes the symptom
without saying which direction to fix it in. Rewrote both: names now means
identifiers, never types; a value-typed parameter dereferenced with `->` is
now named directly as the defect to fix, in both the parameter and the
return; and a closing instruction requires the code to actually differ at
the spot a defect was named, not restate the line under a different null
check. Verified against the transcript's own code, rendered back onto a
screen and sent through the real endpoint: this time the fix produces
`ListNode* insertionSortList(ListNode* head)`, correct in both places, on
the first attempt.

If a two-stage description-then-generation split exists on the Mac side
anywhere, the general shape to check for is the same: a model can be fully
capable of stating what's wrong and still fail to act on its own statement
when the instruction only describes the target shape rather than requiring
the before/after to visibly differ.

Asked "so which website is open in Chrome browser" while looking at an
ordinary pricing page, the app answered "I can see that Chrome is open to the
LeetCode Two Sum problem page" — a page that was not open anywhere. Not a
vague guess: a specific, wrong, confident fact.

Cause: `codingMessages` (stage two, `gpt-oss-120b`, which never sees the
image) was being handed the client's *entire* instructional prompt as "what
they asked" — hundreds of lines of formatting rules built by
`BuildScreenPrompt`, not the question. One of those lines is a worked example
teaching the model to name things specifically: `"the LeetCode Two Sum
page"`. A text model with no image and no way to tell an instruction from a
fact took the example as the fact.

This only became reachable because the dead-pipeline fix above brought stage
two to life for the first time. It was always contaminated this way; it had
just never run before today.

Two fixes, both server-side:

1. `actuallyAsked()` extracts just the words after the client's `"THE
   QUESTION:"` marker before forwarding anything to stage two. Falls back to
   the full prompt if the marker is missing, so older or other client
   payloads keep working exactly as before.
2. Stage one's extraction template can now say `"none: not a coding screen"`
   instead of being forced to fill in five headings when there is nothing
   coding-shaped to report. The call site treats that as equivalent to no
   result and falls through to the single-stage path, which already knows
   how to answer an ordinary question about an ordinary screen.

Verified against both shapes of the original failure, not just re-read: the
same full boilerplate prompt against a real IDE screen with a genuine
compile error no longer leaks the LeetCode example, and against a synthetic
non-coding dashboard page it now answers "I have the AIHubMix website open
in Chrome" and routes through the single-stage model, not the coding one.

If the Mac client ever forwards its own full prompt text as the "asked"
field into a second-stage call — check for it, because this exact shape (a
few-shot example indistinguishable from ground truth to a blind model) is
not specific to Windows' prompt, it is specific to handing a whole
instructional document to a model that cannot tell instruction from fact.

**Screen reading switched to Gemini, and a bug that made the coding pipeline
never actually run got fixed. Both live in the shared backend — nothing for
the Mac app to build, but the reasoning matters because it changes what a
screen answer is made of.**

Vision primary is now `gemini-3.1-flash-lite` via Google's OpenAI-compatibility
endpoint (`/v1beta/openai/chat/completions`), not the native `generateContent`
API — verified directly that it accepts the exact `{model, messages, stream}`
shape this file already builds for Groq, including image_url data URIs and the
`detail:"high"` field (Gemini ignores it rather than rejecting it, same as
Groq), and streams the same `data: {"choices":[{"delta":{"content":...}}]}`
shape `contentToken` already parses. Zero format translation needed.

Why switch: built a hard synthetic screen — file tree, an open editor, two
real compiler errors at named line numbers, a failing test with exact
expected/actual values, a build-output panel — and scored eight independent
facts a model would have to actually read, not infer. `qwen/qwen3.6-27b`
(the previous primary) recognised the problem shape and answered from memory,
missing the compile error sitting in red on the screen — the same failure
mode that produced the invented-career answers this file describes elsewhere.
`gemini-3.1-flash-lite` read all eight facts correctly in 1.46s. Also ~37%
fewer prompt tokens than Qwen and no per-minute ceiling, unlike Groq's free
tier. Fallback is still Groq's qwen model if the Gemini key is missing or its
call fails.

OpenAI dropped out of the automatic chain the same day: every model on that
key returns `"account is not active, please check your billing"`, confirmed
by calling it directly rather than inferred from a log line. The code path is
gone, not just unreachable — cuts a wasted round trip on every double-failure.
Restore it as a third tier if that account is ever reactivated.

**Separately, and worth knowing even though it's a pre-existing bug rather
than something this change introduced:** the two-stage "read the screen as
text, then have a coding-specialist model write the answer" pipeline
(`readScreenForCoding` → `codingMessages` on `gpt-oss-120b`) had been
returning empty text on every single call, for every provider, since it was
written. `contentToken()` strips the `"data: "` SSE prefix itself — its other
caller (`streamUnlessRefused`) passes the raw line and that's correct — but
`readScreenForCoding` was *also* stripping the prefix before calling it, so
the JSON got double-stripped and every parse threw and was swallowed. Every
screen-analyze request silently skipped the two-stage path and fell through
to the weaker single-stage one, where the vision model both reads the screen
and writes the code itself — which this same file's comments already
describe as unreliable ("asked to fix an LRU Cache, three attempts, three
different broken implementations"). Fixed by passing `line` straight through,
matching the one call site that was already doing it correctly. Verified live
against production: a real `/analyze-screen` request now streams from
`openai/gpt-oss-120b` (the coding-stage model) instead of the vision model,
and the fix it produced compiles and is correct — `import
java.util.concurrent.Callable`, `Exception` → `RuntimeException`, retry logic
untouched.

Both changes are deployed and live on the production backend as of
2026-08-22, tested end-to-end against the real `/analyze-screen` endpoint —
not just in isolation.

**Security audit, three fixes.** The screenshot stash on the backend could
exhaust the heap: two hundred images at up to eight megabytes each is 1.5 GB
against a 1.38 GB heap, and the count was global so one caller filling it
denied service to everyone else. Now two megabytes per image, four per
identity, sixty megabytes across everyone measured in bytes. Already live —
nothing for the Mac app to build, but worth knowing the shape of it.

**Never write personal details into the speech vocabulary file.** That file
is plain text, because the speech engine reads it directly and cannot decrypt
what everything else on disk is protected with — and it was carrying the
candidate's email address, LinkedIn URL and city, lifted out of their resume
and left unencrypted beside files that are not. Filter emails, URLs, phone
numbers and anything mostly digits.

It is an accuracy fix as much as a privacy one. A resume from Illinois put
"IL" in the vocabulary, and a vocabulary hint is exactly the nudge that turns
"I'll" into "IL" in a transcript. Two-letter capitals go. Be careful with the
domain test though: ".NET" is a framework the candidate may be asked about,
so only treat a suffix as a domain when something precedes the dot.

**Delete the live transcript file when the app closes.** Everything else the
app keeps is encrypted; that one is not, because the engine writes it, and it
held the last thing an interviewer said until the next launch overwrote it.
It is a scratch file for the turn in progress and has no value afterwards.

**The screen is used when the question is about the screen — not whenever the
screen is being watched.** This was written the wrong way round: everything
except a short list of personal questions went down the screen path. So "tell
me what is Java?" was answered by sending a photograph of the desktop: three
times the tokens, a worse answer, and the minute's allowance exhausted on a
question that never needed a picture. Watching became a tax on every question
rather than a feature for some.

Use the screen when the question says so — "solve this", "this error", "can
you see" — or when the previous answer came from the screen and this one
continues it, which is how "and what is the time complexity?" keeps working
after "solve this". Track that continuity with a flag set when the screen path
runs, not by looking for the word "screen" in the question: "can you solve
this?" does not contain it.

**Preparing screenshots only happens during an actual interview.** Making
screen answers the default quietly turned the two-second capture into a
screenshot every two seconds for as long as the app was open, uploaded
whenever the picture changed — which while somebody is working is constantly.
Around eleven megabytes a minute of their connection, and their screen.
Gated on the microphone having been used in the last five minutes: open the
app and leave it, and nothing is captured at all.

**And not at all on a machine that cannot hide the app from a capture.** The
fallback drops the window opacity to zero for ninety milliseconds. Once,
before an answer, that is invisible; every two seconds it is a flickering
window. Probe once and cache the answer — the probe sets the exclusion flag
and puts it back, so asking repeatedly churns the flag and leaves brief
windows where the app really is capturable.

**The compact overlay must strip code fences.** The main window lifts fenced
code into a monospace panel and stopped stripping fences so it could find
them. The overlay has no such panel and got the same text, so a candidate in
compact mode — used when someone is sitting across a desk — read their answer
with ```cpp printed through the middle of it. Strip the fence lines, keep the
code: in compact mode that window is the only place it appears.

**Collapse code in older history turns.** Every prompt carries the last few
turns, so a behavioural question asked after a coding one arrived at the
model with sixty lines of C++ attached, charged for on every request from
then on. The most recent turn keeps its code, because "can you optimise
that?" needs the thing being optimised; older turns keep "[code given]".

**Screen answers are on by default, and the toolbar button does the thing.**
"Watch screen" was a toolbar switch that started off every launch, so the
feature most likely to matter in a coding round was the one a candidate had
to remember to arm with an interviewer already talking. It is now a setting,
on by default and remembered. The toolbar holds the action instead: READ
SCREEN with F8 beside it, and pressing it reads the screen there and then.
The label no longer changes when pressed, because a control whose text
changes is read as a switch and this one is not.

**Nothing heard at all stops the microphone after 45 seconds, not 3 minutes.**
Three minutes is right for a pause inside a conversation. It is far too
patient for a session where not one word arrived, which is a key pressed by
mistake — and waiting three minutes to notice turned a stray press into a
notice that appeared over and over. Once anything has been said, the old
three minutes applies for the rest of that session.

**The idle notice goes in the badge, never in the answer.** It used to be
written into the answer panel, so an answer somebody was still reading was
replaced by a message about the microphone — and it fired exactly when they
were reading a long one with the mic still open.

**A rate limit is reported as a rate limit.** "The AI service is temporarily
unavailable" is true and useless: nothing is broken, this minute's allowance
is spent, and it returns on its own. The message now says so with a wait
time, and refuses to report a wait under fifteen seconds — an early version
printed "try again in about 1 seconds", which is worse than saying nothing.

**A 429 fails at once rather than three times.** Splitting the screen read
from the code writing added an attempt at the front, so a rate limit failed
through the read, an eight-second retry, and a fallback to the same model on
the same key. Sixteen seconds to learn what was known at the first response,
and it looked like a fault rather than a limit.

**Only a screen that moved counts as a second view.** A page with a live
"2,332 Online" counter produces different bytes every two seconds, so every
capture was kept as a new view and every question carried two pictures of the
same screen — twice the tokens for nothing. A coarse 16x16 greyscale
signature tells scrolling from a ticking counter.

---

---

## The speech engine is one file, shared, and it had forked

`speechmatics_engine.py` lives in the Windows repo and the Mac app depends on
it. They had drifted apart without either side being able to tell.

The Mac was running a compiled build of 1,074 lines against a source of
1,982 — from before `SARVAM_LANG_MAP`, before `--language`, before
`additional_vocab`, before the melia-1 rejection handling. Telugu arriving as
confident English nonsense on the Mac was a bug already fixed here months of
commits ago; the Mac simply could not reach the fix.

Three changes so one engine now serves both:

**`--sysfifo` exists.** It never did on this side — checked the full history,
not just HEAD, so it was not lost in a refactor. It was a Mac-only addition
living in a build nobody could rebuild. macOS cannot capture system audio in
a helper process at all: the helper does not inherit the app's
screen-recording grant, so the OS hands it silence rather than an error, which
is why it looks like a quiet room. The Mac therefore runs a CoreAudio tap
in-process and writes 16kHz mono s16le to a FIFO. The engine now reads that
FIFO as its system-audio source, presented as something with a `.read()` so
the mixer, the hot-swap logic and the level probes need no knowledge of it. A
writer that closes is reopened rather than treated as the end, because the app
may restart its tap between turns. Windows never sets it and opens a WASAPI
loopback as before.

**Single-dash long options are accepted.** The Mac passes `-mode both`,
Windows declares `--mode`, and argparse rejects the former outright — a shared
build would refuse to start on the Mac and look broken rather than
misconfigured. Normalised before parsing, so neither app has to change.
Unknown short flags are left alone.

**The device hunt is skipped when a FIFO is given**, or the engine would open
a loopback as well and mix the machine's own output into a feed that already
contains it.

**The app must be able to notice the engine going deaf.** The speech engine
can fail in a way that looks exactly like success: connected, reporting
online, microphone level moving, and no words ever coming back. Three separate
bugs in the audio reader produced precisely that shape, and every one was
found by a person noticing an empty transcript rather than by the app noticing
anything.

That is the failure a user can neither diagnose nor work around. The app looks
healthy, so they assume they are doing something wrong, and the interview is
over before anybody works out otherwise.

The engine already says enough to catch it: it prints when the microphone
hears speech, and it prints how many characters came back. Speech arriving
with nothing returned for twelve seconds is the signature. Either line alone
is worthless — silence is normal and so is a lull — but the pair is decisive.
Warn at most once a minute, or the warning buries the answer it is warning
about.

**Session refusals fail closed now, and there are tests beside the engine.**
`quota_exceeded` — reachable simply by having both apps open, since the
account has a concurrent session limit — matched nothing, so it retried
forever behind a UI saying "connecting". Exactly the blocked-contract failure
we had already fixed once, arriving through a different string.

Adding strings one at a time loses that race by construction: every server
refusal nobody has met yet becomes an infinite retry. So the default is
terminal and the transient cases are enumerated instead. `not_allowed`,
`quota`, `forbidden` and 403 all exit as auth failures, which makes the app
drop its cached token and refetch — right whether the account was blocked,
over quota, or the key replaced, and it recovers by itself when the condition
clears.

`tests/test_engine_contract.py` runs anywhere and checks the promises both
apps are built against: single-dash normalisation, the three modes, sysfifo,
both key variable names, APP_DATA_DIR, fail-closed refusals, Sarvam routing,
the melia downgrade, the max-delay floor. `tests/test_fifo_stream.py` needs a
kernel FIFO and skips on Windows with a message saying so — run it on macOS or
Linux before merging any change to the reader.

The rate assertion is the one that matters and generalises past this file:
anywhere data is synthesised to fill a gap, assert the rate and not only the
content. "Produces silence when quiet" is true at 1x and at 470x alike, which
is why two rounds of correctness testing missed it.

**The FIFO reader has to be paced like an audio device, not read like a file.**
This is the bug that replaced the one below, and it was worse. A read on a
quiet FIFO raises EAGAIN, and answering that by manufacturing a chunk of
silence and returning immediately means the caller loops and silence is
produced as fast as the CPU allows. Measured on Mac at 141,980 silence chunks
— 14,198 seconds of audio — in a thirty second run against twelve seconds of
real speech. About 470x realtime, burying the speech at 400:1, and the
transcript came back empty.

Worse than what it replaced, because it broke the normal path rather than the
edge case: a session that never cycled its writer still worked under the old
bug, and nothing worked at all under this one.

A device hands over 1600 frames every 100ms and blocks in between. A FIFO
hands over what it has and says EAGAIN, so the waiting a device does for free
has to be done explicitly. select() on the fd with the remainder of the chunk
period does it: it returns the instant data arrives and costs nothing while it
does not. Every path out of read now takes about one chunk duration — audio,
silence, quiet writer, no writer at all.

The test that catches this is rate, not behaviour. "Does it produce silence
when quiet" passes at any speed, which is why two rounds of state-machine
testing missed it. Feed N seconds and assert the reader consumes about N
seconds.

**The FIFO reader survives a writer that comes and goes.** The first version
died the moment one closed, which on macOS is a normal event rather than an
edge case: the CoreAudio tap stops and starts while the engine keeps running,
and every mode switch restarts it. Measured on Mac at 85,895 lines of "I/O
operation on closed file" in fourteen seconds, never recovering, with the
transcript gone for the rest of the session.

Two faults compounded. The reopen closed the handle and then called a blocking
open() on a FIFO with no writer, which does not return; and the closed handle
was left in place, so every later read raised on it rather than retrying. The
object was permanently broken while looking alive.

Opened O_NONBLOCK now, so nothing ever blocks. A read raising BlockingIOError
means a writer is attached and quiet — silence for the gap, handle kept. A
read returning empty means every writer has gone — let the handle go and
reattach on the next read. Those two cases are exactly what needs telling
apart and the kernel already distinguishes them, so no timers are involved.

Reattaching is attempted on every read that finds no handle, not on a timer: a
half-second throttle was costing half a second of audio each time the tap
cycled, and the tap cycles on every mode switch, so that is the interviewer
speaking rather than idle time. Only the logging is throttled, to once every
five seconds.

**Three Windows-shaped assumptions removed**, so the engine is genuinely
platform-neutral rather than portable-if-you-squint. All three were found by
the Mac session running it, not by reading it.

`APP_DATA_DIR` is honoured when set, falling back to `LOCALAPPDATA`. That
variable is Windows-only, so on macOS the path fell through to a temp
directory: latest.txt, pause.flag and reset.flag written to /var/folders while
the app polled Application Support. The engine would run perfectly and the app
would show an empty transcript forever, with no error at either end. A failure
invisible from both sides is worse than a loud one.

`SPEECHMATICS_API_KEY` is accepted as well as `SM_API_KEY`. Two names for one
thing because of which was typed first, and renaming either would break the
other side for nothing.

`--mode mic` exists again. macOS falls back to it when its CoreAudio tap is
refused permission or crashes mid-session. Dropping it turned a
degraded-but-working fallback into an engine that refuses to start, which is
the worst direction for a fallback to fail in. In that mode system audio is
not probed at all, since the whole premise is that it cannot be captured.

**Telugu does not work on Windows either, and the reason is not the engine.**
The Sarvam path reads `SARVAM_API_KEY` from the environment, the Windows app
passes it from config, and that config field defaults to empty with no UI to
set it. So it is empty on every install. The engine exits with "SARVAM_API_KEY
not set" rather than transcribing. Whoever adds a key needs to add it to both
apps and to the settings UI; the shared engine is not the missing piece.

**What still needs deciding, and it is not a code question:** this engine has
no owner and no versioned artifact. The compiled binary lives in neither
repo, survives only in local build folders, and a clean clone of the Mac repo
cannot produce a working app — it has the `.spec` but not the `.py`. Both
sides can silently run different engines and neither can tell. A tagged
release built for both platforms would fix that; copying a binary between
machines will not.

## Nine changes after 1.0.17, none of them shipped yet

Recorded 2026-09-11. These landed over the week after 1.0.17 went to the Store
and this file was not updated with them at the time, which was the rule being
broken rather than an oversight worth repeating. Store users still have 1.0.17
and have none of this.

Several came from the Mac side or were found on both at once. Where that is
true it is said, because it is the argument for keeping this file current:
neither platform found all of them.

**Reading our own answer aloud was treated as a new question.** `d391348`. The
product exists so an answer appears and the candidate says it. In practice mode
the microphone hears exactly that, the words return as a transcript, and the
app answered itself - replacing the answer being read half-way through,
charging a credit, then doing it again. Nobody reports this as missing echo
suppression; they report that the answer disappears while they read it.
Compared against the text on screen rather than against audio, since the screen
is what they can be reading, and by vocabulary overlap rather than sequence,
since someone reading aloud paraphrases, skips and adds filler. At or above 55%
overlap it is not a new question. Below eight words it does not judge at all -
"and the complexity" or "I use Docker" share words with any answer by accident,
and swallowing a real follow-up is worse than the bug.

**Plain questions were taking the screen path.** `6ae0397`. Measured against
production: spoken answer 0.64 s, screen stage 1 3.89 s, screen stage 2 2.87 s.
Seven seconds against half a second. Any question that merely failed to look
personal was routed through a photograph of a code editor and two models - ask
"solve this", then "what is Java", and Java went the slow way. A follow-up now
has to look like one: it either joins onto what came before (and, so, what
about) or points back at it (that, this, it). The first draft used a word count
and let "what is Java" straight through, because it is three words and "and the
time complexity?" is four. Length cannot separate them; standing alone can.
"Why" and "how" are deliberately not openers on their own, or "why is Java
slow" would read as a follow-up. Anything naming the screen still takes the
screen path first.

**The engine now emits the segment confidence it already computed.** `678ccdb`.
Average word confidence was calculated per segment and thrown away unless the
segment was dropped, so both clients were judging whether a transcript was real
by looking at its grammar. The Mac session measured why that cannot work:
scoring by function-word ratio put "Explain TCP three way handshake" at 0.20
and the worst non-English garbage at 0.22. They overlap, so any threshold
catching the noise also rejects a legitimate short technical question. They
reported the negative result instead of shipping it, which is why this fix
exists. Confidence measures the right thing - speech in another language
transcribed as English scores low precisely because the recogniser was
guessing. One line per segment, ">>> SEGMENT CONF: 0.42". Clients can now hold
a stricter floor for answering than the engine holds for displaying: showing a
doubtful line costs nothing, spending a credit on it is a decision that should
have evidence.

**The continuation chain was extending its own deadline.** `6c98dfb`. The
window was measured from the last submission, and a merge is a submission, so
every merge pushed the deadline forward and the chain could only end if the
speaker went quiet. Background speech never does. One API call and one credit
per fragment, the answer replaced mid-read, the question growing into a
paragraph of noise. The Mac session hit it first and measured roughly two
hundred credits in five minutes; Windows had it identically. Four independent
bounds now, so no single one has to be right: the window anchors to the chain
start which a merge never moves, at most two merges whatever the clock says, at
most sixty words merged, and a fragmented-noise test ported from the Mac
AutoTurnDetector. That last one refuses to judge below twelve words and five
stops, so a genuine "Okay. Sure." is never caught - my first two noise samples
were eleven words and were correctly refused, which is the floor working rather
than the detector failing.

**The Speechmatics session is closed before the engine is killed.** `2349f80`.
A killed engine never closes its websocket, so Speechmatics holds the session
slot until it times out server-side, and the account has a limit on concurrent
sessions. Every engine restart, every settings change and every app close left
a ghost holding a slot; the orphan cleanup at startup did the same, and that
one is worse, since an orphan has been holding a slot unattended since the app
last died. The shutdown.flag mechanism already existed and the engine already
exited cleanly on it - neither kill path used it. Both now write the flag, wait
1.5 s, and kill only past that. Found from the Mac side, which exhausted the
shared quota with the remains of its own test runs: with one account, a leak on
either platform starves the other, and nothing on either machine connects the
two events. A Windows leak silences a Mac user mid-interview.

**A busy account and a broken key no longer share an exit code.** `73f6bf6`.
They need opposite responses: a key is permanent and only the user can fix it,
a full account is temporary and clears the moment another device stops. Sharing
code 2 meant a busy account was reported as "fix your Speechmatics key in
Settings" - wrong, unactionable - and it stopped the retry loop, so the app
stayed dead after the other device finished and only a relaunch revived it.
Quota refusals now exit 4. The app says another device is using the account and
retries in twenty seconds. It also throws the cached token away on that
refusal, which is the part that cost hours: the minted token is cached to disk
for an hour and stays valid when the account behind it changes, so after the
key was swapped server-side both machines kept using a token pointing at the
old exhausted account. Deleting sttkey.json by hand was the only thing that
moved it. Mac caches the same token in the Keychain and had the identical
asymmetry - check that the Keychain copy is discarded on a quota refusal too,
or a correct server-side fix will again look like it did nothing.

**The plan's real limits are read out of the token the app already holds.**
`e21902b`. The Speechmatics token is a JWT and its claims carry the numbers
that decide whether the product works: connection_quota is how many people may
transcribe at once across the whole account, account_type says which plan.
Nobody knew the number. It is two - two customers, ever, simultaneously - and
it was found only after a day of chasing symptoms. It was sitting in every
token the app had ever received. The Mac session suggested reading it and it is
the best technique either side produced that week: no API call, no portal
access, no credential beyond a string already in memory, and it answers "what
are the real limits" for an account nobody can log into. Logged on every fetch
with an explicit warning at two or below. Never throws - a token whose shape
changes must not stop the app transcribing; this is information, not a gate.

**A month of interview audio was accumulating on disk.** `3e17264`. Every
session records itself. Nothing asked for it, nothing plays it back - the
Sessions panel only ever deletes these - and nothing removed them. Measured on
one machine after a month: 77 files, 457 MB, individual recordings up to 64 MB,
279 MB of it more than a week old. Two reasons that matters and the second is
larger: it is somebody's disk, and it is a month of their interviews kept
indefinitely by a product whose entire value is discretion, without anyone
having chosen that. Recordings older than seven days are now removed by the
sweep that already runs at startup, sharing its cutoff so there is one
retention rule rather than two. Transcripts are untouched - verified the
pattern matched 77 recordings and zero of 374 transcript files before shipping,
because a glob that deletes the wrong thing here destroys the feature the panel
exists for. `678ccdb` later pinned it to two explicit patterns, on the Mac
session's point that a rule which is safe because somebody checked is weaker
than one that is safe because it cannot match. Whether to record at all is a
product decision and was not made here - it is open on both platforms.

**Screenshots upload when the screen changes, not every two seconds.**
`a7d70e5`. The check meant to stop repeat uploads hashed the PNG bytes, and a
hash of exact bytes almost never matches on a real screen - a caret blinks, a
clock ticks, a counter changes, and a handful of pixels gives a completely
different hash. It never once stopped an upload. From a real session, every two
seconds without pause: 528 KB, 529 KB, 542 KB, 547 KB, 546 KB - roughly fifteen
megabytes a minute of the user's connection, for a screen nobody was asking
about. LastCaptureSignature already existed for exactly this distinction, 16x16
in sixteen greys, and is what tells scrolling from a ticking counter a few
lines further down. This may also be why answers felt slow: a question competes
for the same upstream as a 500 KB upload that had no reason to be in flight.

### The shape these keep having

Four faults that week read as correct and did nothing when run: a guard that
cannot fail (the byte-hash dedupe), a check that answers a narrower question
(grammar scoring standing in for confidence), recovery behind an unreachable
branch (the OpenAI third try on a lapsed account), and a bound that resets
itself (the continuation window). If a fix on the Mac side has one of these
shapes, it is worth running rather than reading.

### Still open on both sides

- Speechmatics is Free with a 2-session quota. This is a purchase, not a code
  change, and it blocks launch on either platform.
- The debug log is appended one line at a time with File.AppendAllText, opening
  and closing the file roughly ten times a second while listening. Bounded per
  run since it is truncated at launch, so waste rather than growth.
- The engine still has no versioned artifact. Unchanged from the note below,
  and still the thing most likely to make the two apps silently differ.

---

## 2026-09-11, after 1.0.18: one mode, and it listens to both

The biggest change on Windows since the nine fixes, and the one most worth
copying, because it deletes a setting rather than renaming it.

**Practice and Real interview are gone. There is one mode.** They were never
two modes: they differed in exactly one thing, which audio source was open -
the interviewer arrives through system audio, the candidate through the
microphone. Opening BOTH answers both, and the choice stops existing.

The choice was worth deleting rather than relabelling because getting it
wrong fails silently. A real interview left on Practice listens to the
candidate instead of the interviewer. Nothing errors, the mic ring lights,
the engine reports healthy, and no answer ever arrives - the user concludes
the product is broken. Three names were tried for this setting over the
weeks ("System audio only / + my voice", then "Real interview / Practice")
and renaming a trap does not disarm it.

**This was not safe before the read-back fix.** With the microphone open
during a real interview the app hears the candidate read its answer aloud and
treats it as a new question - the answer they are half-way through reading is
replaced by an answer to itself, and they are charged for it. `d391348` is
what makes one mode possible, so on Windows it is now load-bearing rather
than a nicety. If Mac merges the modes, that detector has to be there first.

`MicCaptureEnabled` survives as a Settings switch, not a mode: default on,
off means real interviews still work and practising alone does not, and the
card says exactly that instead of naming an audio topology. Nothing migrates
- same flag, different question.

The toolbar is now one control, AUTO | MANUAL, and it is only ever about WHEN
the app answers. It also stopped being a dropdown: a menu hides the state
until you open it, and this is state a user needs at a glance mid-interview.
Auto/Manual no longer restarts the speech engine either, since it cannot
change the capture mode any more - that restart was a visible stall on every
flip.

The Manual card states the real reason it is more accurate, which is worth
copying verbatim because it is true and specific rather than marketing: in
Automatic the app infers where a question ended from a pause, so an
interviewer pausing mid-sentence to think gets answered half-way. Space
removes the inference.

## Two measurements worth having on Mac

**The Speechmatics session close takes ~3.9 seconds.** Windows waited 1.5s
before killing the engine, which is less than half of what it needs, so every
single app close stranded a session slot until the server timed it out. The
number was a guess and it was wrong twice - once blamed on a recording being
flushed first, then observed again with nothing to flush at all.

Rather than pick a third number, the code now MEASURES it and logs the real
elapsed time on both paths. First run after raising the bound to 6s:

    [ENGINE] Engine closed its Speechmatics session cleanly in 3893ms.

"Cleanly" is the word that matters - before this it was always killed. A
longer bound costs nothing when the engine is quick, because WaitForExit
returns the moment it exits. If Mac kills its engine on a timer, check the
number against 3.9s.

The orphan-cleanup path deliberately keeps its short 1.5s bound, and the code
says why: it runs synchronously in the MainWindow constructor before the
window is shown, so every millisecond is a frozen startup, and six seconds of
white screen to reclaim a slot that has ALREADY been leaked since the last
crash is the wrong trade. It cannot be made async either - the shutdown flag
must be written before our own engine starts, or the new engine reads it and
exits immediately.

**The screen was being captured every two seconds while muted.** ~500 KB
captured and encoded, several hundred milliseconds of CPU, for a question
nobody can be asking while the microphone is off. The only guard was "the mic
was used within five minutes", so one press of Space bought five minutes of
capturing whatever was on the screen - about a hundred and fifty captures of
somebody's private desktop that nothing would use.

Now fifteen seconds while muted, two while listening, and unmuting prepares
one directly rather than waiting for the next tick - which is what lets the
muted interval be long without costing the first question its screenshot.
Separate from `a7d70e5`, which stopped the UPLOADS; this is the capture
underneath them, which ran regardless.

---

## 2026-09-11, evening: an enterprise pass on visible text

The owner reads certain patterns as "AI generated", has now said so for both
the website and this app, and they are cheap to avoid on Mac from the start.

**Keep out of anything a user sees:** em and en dashes, middle-dot separators,
letters typed with spaces to fake tracking ("A I   A N S W E R"), marketing
taglines under the product name ("Interview Intelligence", "tailors every
answer"), glossy highlights, coloured glows, and emoji used as icons in the
toolbar. WPF has no letter-spacing property, which is why the fake-spaced
labels existed; SwiftUI has `.tracking()`, so Mac never needed the hack, but the
taglines and dots are worth checking for.

**The model picker was removed.** It offered "Fast" and "Accurate (GPT-4o)".
The backend chooses the model itself and ignores the provider label the client
sends, and the OpenAI account behind GPT-4o has been inactive since 2026-08-22,
so the card promised something nobody could get. If Mac still shows a model
choice, it is equally fake.

**A status message must never live only in a tooltip.** When the Auto/Manual
pill became a two-segment switch, its notice text moved into a tooltip, and
nine warnings went invisible at once, including "Another device is using your
account" and "Not transcribing. Restart the app." Nobody hovers a tooltip. The
message now replaces the switch for four seconds, the way it replaced the old
pill's label, and the wording is sentence case rather than shouted capitals.

**Smaller changes, all visible:** the credits badge reads "5.0k credits, 21h 53m
left" instead of emoji; keyboard shortcuts are drawn as key caps instead of a
sentence joined by dots; the sessions list date is "Sep 11, 2026, 4:05 PM"; and
long Settings descriptions were cut to one or two sentences while keeping every
fact they carried. Two of those facts were dropped by mistake in the first draft
and put back (the F7 shortcut, and "support varies" on stealth mode), which is
the reason to compare old and new text line by line rather than rewriting blind.

---

## 2026-09-11, late: screen answers, measured

**Backend, shared, so Mac gets it without a client change** (commit `773b121`).
A screen answer is two model calls: stage one reads the screenshot into text,
stage two writes the answer from that text. Stage two never sees the image, so
it moved from Gemini to Cerebras gpt-oss-120b. Measured from the server, same
prompt, first token / full answer in ms, five runs each:

    cerebras gpt-oss-120b   166/246   236/289   335/411   113/166   151/209
    gemini-3.5-flash-lite   653/1165  698/1052  601/953   604/960   522/928

Full answer time is the number that matters here, not first token: the backend
buffers the whole coding answer to repair pointer signatures before sending
anything. Checked against the REAL 2,864-character stage-two prompt on three
problems before shipping, all passing SAY THIS / DETAIL / balanced fences / not
truncated, including Insertion Sort List with a value-typed `ListNode head`,
which Cerebras rewrote to `ListNode* insertionSortList(ListNode* head)` itself.
Stage two has its own 1800-token cap now, because gpt-oss spends part of the cap
reasoning and a class cut off mid-method does not compile.

Stage one, the verbatim copy of the problem statement on Gemini, is now the
larger share of the wait. It is left alone on purpose: it is what the code is
written from.

**Windows client: a staleness window shorter than its capture interval.**
Prepared screenshots are taken every 2s but were only usable for 1.5s. For the
last half second of every cycle the shot had already expired, so a question
asked then, about a quarter of them, captured the screen again while the
candidate waited AND uploaded the full image inside the request instead of the
id already on the server. The comment beside the value argued for four seconds
and the number never matched it. Now 2.5s, one interval plus a capture. If Mac
prepares screenshots on a timer, compare its staleness limit with its interval.

---

## 2026-09-11, night: an error handler that only printed

**This one is in the SHARED engine, so it is Mac's bug too, in the same lines.**

`speechmatics_engine.py` registered this:

    ws.add_event_handler("Error", lambda e: print(f">>> WS ERROR: {e}", flush=True))

A Speechmatics Error ends the session: the server stops listening and closes.
The handler printed it and nothing else in the process ever learned. Captured on
a real machine, from the owner's own log:

    13:04  WS ERROR: idle_timeout, no audio sent within the last 1h0m0s
    ...    seven hours of HEARTBEAT lines, process alive, socket dead
    20:00  user presses Space and waits ELEVEN SECONDS

The engine kept running, kept reading the microphone, kept heart-beating into a
connection nobody was reading. The auto-reconnect loop that has always been
there never ran, because nothing raised. The first thing to notice was a person
pressing a key.

Fixed by recording the error and letting the read loop raise it, which is
exactly what the shutdown flag already does. It leaves through `ws.run()` into
the existing `except`, where the text is classified as it always was: a bad key
still exits 2, a full account still exits 4, and a drop like idle_timeout takes
the retry-with-backoff path. Cleared before every connection attempt, or the
first drop would make every reconnect raise at once.

If Mac ships its own copy of this file, it has the same dead handler.

**Windows side: the kill path made the user wait for a corpse.** The graceful
close added this morning waits up to 6s for the engine to close its session, and
a hung engine can never answer, so the wait always ran out in full. Measured in
the same incident: 6003ms of an eleven second delay, spent while the user was
pressing Space. It now waits only when the engine is actually online, because a
disconnected engine has no session to close politely. The 6s stays for the live
case, where a real close was measured at 3.9s.

Rebuilding the bundled engine is required for this to reach users:
`powershell -ExecutionPolicy Bypass -File toolsuild-engine.ps1`, then build the
app. The Windows binary shipping today is a PyInstaller build, so editing the
.py alone changes nothing a user runs.

---

## 2026-09-11, audit: two faults found by auditing, both silent

**The speech vocabulary was being erased on every engine restart that fetched a
key.** WriteVocabFile builds a word list from the resume, company and job
description and writes vocab.txt, which the engine feeds to Speechmatics as a
custom dictionary. It reads the resume from a WPF TextBox, and it is called from
StartSpeechmaticsEngine AFTER this line:

    await UserSession.EnsureSpeechmaticsKeyAsync(...).ConfigureAwait(false);

ConfigureAwait(false) abandons the UI thread, so the rest of that method runs on
a thread-pool thread, where touching the TextBox throws. The catch was:

    try { resume = ResumeTextBox?.Text ?? ""; } catch { }

From the owner's log, same app, same day:

    12:04  Wrote 170 interview terms     key cached, no await, UI thread
    20:00  Wrote 0 interview terms       key fetched, await, pool thread

Zero terms costs the recogniser the candidate's name, their technologies and the
company - precisely the words it gets wrong - and it reported "Wrote 0" as though
that were a normal result. The resume is now read through the Dispatcher, and an
empty vocabulary logs what was missing instead of looking like success. If Mac
builds a vocabulary the same way, check which thread it reads the UI from.

**A rejected token signed the user out permanently, mid-answer.** On HTTP 401 the
answer path called UserSession.Clear(), which wipes the refresh token and deletes
the session file, then switched to guest. A paid plan became guest credits in the
middle of an interview, recoverable only by logging in again.

It could not have been avoided by refreshing, because TryRefreshAsync opened with

    if (!IsTokenExpired()) return true;

IsTokenExpired is the CLIENT's opinion: a saved timestamp under 55 minutes old.
When the server rejects a token the client still believes in - a revoked session,
a slept laptop, clock drift - the refresh returned "true" having done nothing, so
the token was unrepairable by construction and destroying the session was the
only path left. The code even had a comment naming this outcome; the mitigation
beside it called the same unusable refresh.

TryRefreshAsync now takes force, which skips that check, and refusals are logged
rather than silent. A 401 forces one refresh and retries once; the sign-out
happens only when the refresh itself is refused, which is the only real evidence
the session is gone. Mac shares this backend and this Firebase flow, so if it
clears a session on 401, it has the same defect.

---

## 2026-09-11, night: why the answers sounded like a textbook

The owner's words: the answers are "very robotic and difficult to read like a
real candidate is speaking in real interview". He was right, and the cause was
not the model. It was our own prompt arguing with itself.

`AppendSharedVoiceRules` tells the model to say what a thing is for and where
you have met it, and carries a worked Java example doing exactly that. Then
`BuildFormatReminder`, for a simple definition question, said:

> Do NOT mention your background, job, project, company, or personal experience
> unless the interviewer asked about it.

Two rules pointing opposite ways. The format reminder wins, because it is
placed in the user message directly above the question, which the code's own
comment says is where the model looks hardest. The production transcript shows
what came out:

> "Java is a statically-typed programming language that runs on the Java Virtual
> Machine, letting the same compiled code execute on any platform with a JVM."

**How this was fixed, and the part worth copying.** The prompt was reconstructed
from the C# source, sent to the live Cerebras model, and scored on one thing:
does the first sentence open by classifying the term. Ten definition questions
per variant.

| reminder text | opens "X is a ..." |
|---|---|
| what shipped | 8 of 10 |
| ban the bare term | 3 of 10 |
| name the shape, and ask for an action verb | **0 of 10** |

Two details decided it. The ban has to describe the opening mechanically and
say a leading "A" or "An" does not exempt it, because banning only the bare
term still produced "A hash map is a key-value store". And it has to ask for an
action as the main verb, not merely forbid "is", so the model has somewhere to
go: "A hash map gets you a value back in roughly constant time."

**The mistake to avoid.** A first draft scored 0 of 4, was reworded slightly
while being pasted into the C# and never re-measured. Measured properly, that
reworded string scored 8 of 10. Test the exact bytes that ship; a prompt is not
code you can reason about.

Mac builds its own copy of this reminder. No Mac source was reachable from
the Windows machine, so this is a thing to check, not a thing checked: open
`PromptBuilder.swift`, find the branch for a simple definition question, and
see whether it still forbids mentioning your own experience while the voice
rules ask for it. The measurement harness is worth rerunning there rather
than trusting these numbers, since the Mac prompt is assembled differently.

## 2026-09-11, night: the compact overlay showed the wrong end of the answer

Same report, second half: "in the compact it is messy and weird".

`AnswerWindow.UpdateAnswer` called `AnswerScroller.ScrollToBottom()` on every
update. That is right for a chat log and wrong here. This overlay is what the
candidate reads out loud, the words they need are the first ones, and the
scroller caps at 340px, so by the time an answer finished streaming they were
looking at the MORE TO SAY bullets with the spoken answer scrolled off the top.
It now scrolls to the top, and only when a new answer starts, so a reader who
has scrolled is not yanked somewhere else mid-sentence.

The second half of "messy": the spoken answer and the follow-up bullets were
one TextBlock at one size, so the literal words MORE TO SAY printed as a
sentence in the middle of the answer and the bullets looked exactly as urgent
as the words being spoken. They are now two blocks: the answer at 16pt
semibold, then a quiet 10pt label and the bullets at 13pt in a dimmer grey.
The blank line that used to separate bullets is gone, since line height now
does that job and the gaps cost 60px of a 340px budget.

Both were verified by rendering the real `AnswerWindow` out of the built
assembly into a PNG and looking at it, not by reading the XAML.

## 2026-09-11, night: the non-breaking hyphen

`CleanAiOutput` already rewrites em and en dashes, which the owner reads as the
AI-generated look. It matched `[—–―]` and so never saw U+2011, the
non-breaking hyphen, which this model reaches for constantly in compound
adjectives: "statically‑typed", "key‑value", "real‑time",
"self‑healing". It renders as a hyphen that refuses to wrap, which drops a
long compound onto its own line in the narrow overlay. U+2011, U+2012 and
U+2212 now normalise to a plain hyphen.

`CleanAiOutput` was made `internal static` so the test project calls the
shipping function rather than a copy of its rules, and `HumanVoiceTests` covers
all of it, including that hyphens inside a fenced code block still survive.
That suite opens with a self-check proving it can see a non-breaking hyphen at
all, because a sweep for exactly these characters was once written in a shell
heredoc that collapsed the backslashes, reported zero for a file containing
eight, and the zero was passed on as clean.

---

## 2026-09-12: the backend and the website changed under you

All of this is deployed and live. The Mac app talks to the same backend, so most
of it is already yours without a line of Swift.

### Every billable action is now recorded

There was no record of a charge anywhere. `deductCredits` moved two numbers on
the user document and printed a line to stdout, so the product could bill
somebody and never say why. A new collection, `usage_events`, now takes one row
per action: who, what (answer / screen / resume), provider, model, credits, and
the real prompt and completion token counts.

Written inside `FirestoreCreditsService`, which every charge already passes
through, so no caller can forget. It never blocks a request: rows go on a
bounded background queue and a full queue drops the row rather than adding
milliseconds to an answer. It never fails one either; every path swallows its
own exceptions.

Nothing is needed from the Mac side. The rows appear because the backend writes
them.

### Token counts, and a trap in getting them

Both Cerebras and Gemini report tokens only when the request sets
`stream_options: {"include_usage": true}`. Verified accepted on both before
wiring, because that endpoint rejects unknown fields outright and a rejected
request is a blank answer on somebody's screen.

Two things worth knowing if the Mac client ever parses provider streams
directly:

- Cerebras puts usage on a chunk whose `choices[0].delta` is empty, with
  `finish_reason`.
- **Gemini puts usage on a chunk that also carries content.** It does not follow
  the OpenAI convention. A naive "drop the usage chunk" rule deletes words out of
  the middle of an answer.

The backend now captures that chunk and does NOT relay it, so no client sees a
new shape. The Windows parser was checked and ignores an empty `choices` array
safely; the Mac one could not be checked from the Windows machine. **Check
it anyway**: find where the Mac app reads SSE and confirm an empty `choices`
array returns "no token" rather than throwing.

### A credit bug that gave away free usage

Found while auditing before deploy, and it predates all of this.

On `/ask`, if the charge failed for want of credits, the code wrote an error and
returned. The `finally` block then refunded, because no answer had been
delivered. Nothing had been taken, so the refund was a grant: `refundCredits`
adds the cost back, capped at the plan allowance. An account sitting at zero
could press space, be told it had no credits, and be handed five. Repeat and the
meter never runs out.

Fixed: a refund now requires a charge to have actually happened. The screen path
never had this, because it charges synchronously and returns 402 before the
stream body exists.

If the Mac app has any client-side refund or retry logic around a 402, look at
it with this in mind.

### Answers on the website now use the same model as the apps

`app/api/stt/tokens/route.ts` on the website is what the mock-interview and
resume pages call. It still had a full Groq client and defaulted to it. Groq is
gone from the account, so that route now calls Cerebras `gpt-oss-120b` with
`reasoning_effort: "low"`, the same as the Java backend.

A note on how that was nearly missed. The route was first judged dead because a
grep of the website container's logs for its path returned zero. The production
Next.js container logs no request lines at all, so that zero could never have
been anything else. The rule from the last time this happened still holds: prove
the detector fires on something you know is there before believing a zero.

### Measured latency, end to end

From the server, three runs each, time to the first VISIBLE word rather than the
first chunk, because gpt-oss streams hidden reasoning first.

| stage | measured |
|---|---|
| owner machine to server | 82ms warm, 160ms cold |
| answer, Cerebras gpt-oss-120b at effort low | **129ms** |
| answer, Gemini 3.5 flash-lite | 458 to 523ms |
| screen read, Gemini 3.5 flash-lite | 770 to 1276ms |
| Speechmatics | 700ms, the API's hard floor |

An answer is about 210ms end to end to the first word. There is no easy win
left: `gpt-oss-120b` with no `reasoning_effort` never reached a visible word at
all, `qwen-3.8-27b` is also a reasoning model with the same problem, and
`gemma-4-31b` is not accessible on this account (its "59ms" was a
`model_not_found` error, not speed).

Screen reading is the slow stage and it is Gemini's latency, not ours. Shrinking
the screenshot does not help: 640px measured slower than 1280px, which is
variance rather than payload. Cerebras has no vision model, so the only lever is
a different vision provider.

### Provider truth in user-visible text

The site claimed Groq in places the product no longer uses it. Corrected: the
privacy policy listed Groq and omitted Cerebras, which now processes every
spoken answer; the terms named Groq; the homepage said "Groq LPU inference"; the
resume page offered a Groq button that silently resolved to Gemini.

If any Mac screen names a provider, check it against Cerebras for answers and
Gemini for vision.

### OpenAI is removed (corrected 2026-09-14)

An earlier version of this section said the OpenAI key was not dead. It was.
The account has no billing and answers every request with
`429 billing_not_active`, and two website features still defaulted to it, so
both failed on first use: the mock interview (default model `gpt-4o`) and the
resume tailor (default provider OpenAI, which `ResumeTailorService` skipped
only when the key was missing, never when it was unfunded).

OpenAI is now out of the product. The backend has no third-try OpenAI fallback
and the tailor always uses Gemini. The website route maps the `gpt-4o` ids onto
Cerebras, the pickers no longer offer GPT-4o, and the privacy policy no longer
lists OpenAI.

Two strings must stay accepted on the backend allow-list: `"groq"` and
`"openai"`. Installed Windows builds send `"openai"` for anyone who once chose
GPT-4o (`MainWindow.xaml.cs`, `ScreenAnalyzer.cs`). Removing either rejects
already-installed copies. **If the Mac app sends a provider string, check
which one**, and do not remove it from the backend.

Retired by Google and remapped the same day: `gemini-1.5-flash` and
`gemini-1.5-pro` both answer 404 "not found for API version v1beta". The
live-interview picker offered Gemini 1.5 Flash; it is gone, and both ids now
resolve to `gemini-3.5-flash-lite`. If a Mac setting names a Gemini 1.x or 2.0
model, it is dead.

### Admin portal

Rewritten around the new data: per-user credits, answers, screen reads, tokens
and provider cost, against what that user pays. Revenue, refund rate, a
credits-per-day chart, and a live activity feed.

Cost is deliberately not calculated yet. `data/providerRates.ts` ships with
every rate null, and the portal shows "not priced" rather than a number invented
from a price list nobody checked. Token counts are measured and always shown.

`ADMIN_EMAIL` was never set on the server, which meant the admin API refused
every request and the portal had never worked for anyone. Set now.

---

## Where the reasoning lives

The Windows commit messages, `git log` on `windowsNative`, one commit per
fault, each explaining what broke and why the fix is shaped that way. That
history is the point: several bugs today were caused by earlier fixes, and
without knowing why a number was chosen the next session will change it back.

`MAC_PARITY.md` in the same repo is the older feature-gap list and is
**unverified** — it was built by grepping Windows class names against a stale
Mac copy. Treat it as a prompt for questions, not as fact.

## 2026-10-27: the Practice plan shows as "Practice", not the free answers
The website now sells a **Practice plan** ($14.99 a month, Rs 499 in India): mock interviews with live Maya plus 100
answers a month (50 in India). It sits on a free account, so the server's `GET /api/v1/interview/credits` keeps
`plan: "free"` and adds **`practice: true`**. Windows (`MainWindow.xaml.cs` credits refresh, `PlanFacts.cs`): when
`practice` is true and `plan` is `free`, the app uses plan `"practice"` (500 credits a month, not the one-time free trial;
allowance text "Practice plan, answers refill each month"). **Mac: do the same**: read `practice`, and never show a
Practice customer "5 answers, one time" or free-trial upgrade prompts. Older apps ignore the field (they show Free).

## 2026-10-28: two false problem reports from real users (Windows, local, not released)

- A window with no area (a 302x0 SysHeader32 on an AMD laptop) was refused hiding (err 87) and reported as a stealth
  problem. The guard now skips windows with zero width or height; its one second sweep hides them once they have a size.
  Mac: if the Mac hiding guard reports refused windows, skip zero sized ones the same way.
- "Nothing heard yet" (after 90 s with no words) appeared twice to a paying customer in a coding round who was using
  screen reads. It is no longer shown once the screen has been read in that interview. Mac: same rule.
- Server (already live, nothing for Mac): admin speed now means the wait for the first words; `totalMs` keeps the whole
  answer time.

## 2026-10-30: "connection keeps dropping" no longer blames the customer's internet (Windows, local, not released)

- A trial customer saw "Your connection keeps dropping ... weak connection, phone hotspot" on 2026-10-29 while Deepgram
  itself was failing (HTTP 500 on the server's own checks). Now: "Listening is reconnecting", "The speech service dropped
  a few times and Replysis reconnected each time. Words said during a reconnect can be missed, so the interviewer may need
  to repeat a question. Press Ctrl+Alt+F12 to see details." Mac: if Mac has a similar message, word it the same way.
- Server (live, nothing for Mac): the owner is emailed about a part being down only after 3 minutes down.

## 2026-11-01

- Hiding reports: a window with no area (251x0, 302x0 SysHeader32, err 87) is no longer reported from ANY path, not only the guard. 1.0.52 still reported them from the popup path. Mac: nothing to do (Mac checks no window sizes).
- Server, live: the "apps are reporting errors" email no longer counts expected states (no free answers left, trial ended, minor hiding reports). Nothing for Mac.

## 2026-11-02: bug fixes from the full audit (Windows, local, not released)

- Engine: a dropped speech connection in the middle of a question no longer loses the words so far. The transcript is kept across reconnects, repeated words from the audio sent again are removed, and only reset.flag starts a new question. close_timeout=1 so a dead socket is left at once, not after 10 s. Mac uses the same engine file: take this.
- Sign-in and screen messages no longer say connection, internet or network: 'Could not sign in just now. Please try again.', 'That took too long. Please try again.', 'That did not go through. Please try again.' Firebase errors with detail after the code ('WEAK_PASSWORD : ...') now match, and an unknown code never shows raw. Mac: same wording.
- Audio feed: a failed device switch left no capture and, if the default came back, it was never reopened. It reopens now, and two reopens cannot overlap. Mac: nothing to do (Windows audio only).
- App behaviour, Mac please match where it applies: Finish in Auto no longer restarts listening (Space or the mic resumes). Update notices wait for the whole interview and never replace an answer in the compact window. A timeout or 5xx from Google's token service no longer signs anyone out; only a refused refresh does. The answer path no longer waits on a slow token refresh while the token still works (capped at 3 s in its last minute). No first word in 20 s ends the request with 'That did not go through. Please try again.' A speech provider refusal (402, 403, 429, 5xx) shows the service as unavailable, not a network problem. An empty balance is refreshed before blocking and when the window gets focus, so a customer who just paid is not blocked. Free users who run out by voice get the same banner with Upgrade now as F8. Space works after the mic button started listening. An engine that fails to start is retried and says so after 3 tries. Wake reconnects at once and reinstalls the keyboard hook.
- Wording: the stalled speech message no longer mentions networks, VPNs or hotspots. It is now 'Still connecting to speech: Replysis is connecting to the speech service and keeps trying on its own. It starts listening by itself as soon as it connects.' The Interview and Practice mode names are gone from tooltips, Settings ('Use my microphone') and hints. A first word limit of 20 s stays. Mac: match both.

## 2026-11-04: reconnect cut word, wake flag, New session resumes Auto (Windows, local, not released)

- Engine (`speechmatics_engine.py`, shared with the Mac bundle): after a drop the last held word can be cut ("url short"), so
  the replayed audio matched nothing and the phrase came back twice. `_replay_overlap` now also matches without that word when
  it starts the word that comes back, drops the cut word, and matches the rest of that turn on one word or more
  (`transcript["least"]`). Tests in `tests/engine/test_reconnect_words.py`. The Mac engine needs the same change.
- App: the wake flag that kills a dead engine at once is cleared at every engine start, so a later deliberate restart closes a
  healthy engine politely and keeps the end of the question.
- App: New session resumes Auto when Finish (or idle) had paused it.

## 2026-11-04: code review fixes on the audit work (Windows, local, not released)

- Out of answers banner for free users no longer disappears on the next mic refresh (ShowProblemOnce speechProblem false).
- A failed engine start closes the mic and system audio feeds at once; only the "could not start" notice is cleared when it finally starts.
- F8 rechecks busy after waiting for the balance (no double screen read); the balance wait is capped at 3 s on the answer path and F8.
- A failed audio device open releases its capture and device handle (no leak on the 5 s retry).
- The "hearing sound but no words" restart skips the polite close, like wake.
- Engine: a held last word of one or two letters ("I", "a", "so") is never treated as cut off on reconnect. Mac engine needs the same.

## 2026-11-07: bug round 1, sign in (Windows, local, not released)

- Sign-in typing mistakes (wrong password, unknown email, bad email, short password, email already used) are reported marked minor ("-minor" on the problem type), so they never raise the "apps are reporting errors" alert. Disabled account, lockout and real failures still count.
- Closing the sign-in window during the welcome pause no longer reports a failed sign-in; a closed window reports nothing.
- Sign-out also deletes the saved speech token; a refresh overtaken by another sign-in is not treated as refused (refused signs people out).

## 2026-11-07: the free trial is never shown as Pro (Windows, local, not released)

- The server's GET /api/v1/interview/credits reply has "trial": true for the 1 day free trial, which runs on plan "pro".
  Windows ignored it, so a trial customer saw "pro plan", "500 answers each month" with a refill date, and no upgrade
  button when the 50 answers ran out ("No answers left this month ... until they renew").
- Windows now reads it (PlanFacts.PlanFromReply: trial -> "trial", practice -> "practice"), TrialCredits = 250, and:
  plan label "Free trial"; credits window "50 answers to try everything" and "Not refreshed"; running out shows
  "Your free answers are used" with the plans button.
- A signed in free account (trial ended, 0 answers) now reads "Free answers do not refresh" instead of "5 answers, one
  time"; a guest still sees "5 answers, one time".
- Plan names read "Free trial", "Starter plan", "Pro plan", "Max plan", "Practice plan" (no lower case "pro plan").
- Mac: please check the Mac app reads "trial" the same way.

## 2026-11-07: listening minutes kept when their report fails (Windows, local, not released)

- POST /api/v1/usage/listening that fails with 401, 429, 502, 503, 504 or a connection that never opened now puts
  the minutes back into the meter, sent with the next report (capped at an hour). Timeouts and other errors are not
  kept, since the server may have counted them. ListeningBilling.KeepFailedReport + MainWindow.KeepUnreportedMinutes.
  The Mac meter likely drops failed reports the same way.

## 2026-11-07: bug round 4, answer engine (Windows, local, not released)

- The answer stream's in-band "You have no answers left." (server noAnswersLeftEvent; the /ask charge runs inside the
  stream, so this is the usual way it arrives, not a 402) is now treated as out of answers: reported as kind
  "answer-nocredits" (never counted by DiagnosticsController.isRealError, so no owner outage email), and a free trial
  gets its Upgrade banner. Both paths show "You are out of answers. Open the answers badge at the top to add more."
  Mac: check how the Mac app reports this reply; if it sends it as a generic answer error it raises false alerts too.
- A cancelled request with no words yet (the 20 s first word limit) is logged and reported as "answer-first-word-timeout".

## 2026-11-07: bug round 5, screen share and stealth (Windows, local, not released)

- A screen read hides our windows for that one capture and undoes it after. On a computer where full hiding is refused the
  window carries the black box (WDA_MONITOR); the read tried to hide it, failed, and the undo set WDA_NONE, so answers
  showed in a screen share until the guard re-applied it. Now a black box window is never touched by a read, and the undo
  runs only when the read itself hid the window and stealth is still off (WindowStealth.PlanCloak / ShouldUndoCloak).
  Mac: check whether reading the screen ever lowers sharingType on our windows and restores it to something visible.
- Two screens: with Replysis in front (Analyze button), the last work window was clipped to Replysis's monitor and the
  wrong screen was read. Now the monitor of the window being read is used (ScreenAnalyzer.ChooseMonitorWindow).

## 2026-11-07: Bug round 6, settings (Windows, local, not released)

- Settings Save built a blank config, so Keep on top, Detailed answers and the 30% opacity move marker were reset on every save, and the next start put the chosen opacity back to 30%. Now Save starts from a copy of the stored settings. Fresh settings carry the marker. A missing microphone in the list keeps the saved one. Check whether the Mac Settings save has the same blank-object pattern.

## 2026-11-07: Bug round 8, updates (Windows, local, not released)

- The "on its way" update notice stayed up for good when the download then failed; it is now taken down when a check ends with nothing ready, and announced again at the next check. A failed update download is reported as minor (update-download-failed-minor) so it never triggers the owner's "apps are reporting errors" email. Check whether the Mac Sparkle path shows a similar notice that can get stuck, and how it reports download failures.

## 2026-11-07: speech engine, Speechmatics path (Windows, local, not released; same engine file on Mac)

- speechmatics_engine.py: `_clear_ws_session_error()` and the "Connecting" print now run for every key, not only inside the raw key minting branch. Before, with the server's ready made JWT, one session error made every reconnect fail at once for the rest of the session (non-English languages).
- The server's placeholder key "speech-backup-unavailable" (sent when Speechmatics has no token but Deepgram does) now makes the engine print ">>> [SPEECH] No speech key from the server right now; the app will fetch a new one." and exit with code 2, with no FATAL line. Windows treats exit 2 for non-Sarvam languages as "renew the key and restart". Mac: check that exit code 2 without FATAL is retried with a fresh key, not shown as a permanent key error.
- Rebuild the bundled engine for both apps.

## 2026-11-07: Auto no longer slows down as the interview gets longer (Windows, local, not released)

- In Auto the transcript holds the whole interview and the app matched all of it against the answered part every 40 ms on
  the UI thread: about 4 ms a poll after an hour, 8 ms after two. AutoTurnRules.UnconsumedTail now caches the exact match
  per answered part and only checks the transcript still starts with the same characters (0.07 ms two hours in); any other
  change falls back to the full match, so results are identical. Mac: check whether its Auto poll re-matches the whole
  transcript each tick the same way.

## 2026-11-07: round 16, a new user's first run (Windows, local, not released)

- If an antivirus removes the bundled speech engine, the app now says part of Replysis is missing and to allow it in
  the antivirus and reinstall, instead of telling a customer to install Python. Check the Mac falls back the same way.
- Store package declares the microphone (DeviceCapability), and the privacy check reads the Store copy's own switch.
  Mac: check the hardened runtime / Info.plist microphone usage text is present.
- Times sent to the server and read from session files use a fixed calendar (a Thai Windows sent the year 2569).
  Mac: check any custom date format sent to the server uses en_US_POSIX.
- The app passes APP_DATA_DIR to the engine so both use the same folder (the Mac already does).

## 2026-11-07: round 17, phone only and alert emails (Windows, local, not released)

- Banners were reported to admin by their title, so "No answers left this month", "You have 0 answers left", the month's limit and "no microphone" counted towards the "apps are reporting errors" email. Windows now reports a problem once by its kind, with "-minor" for a customer's own state (NoCredits, NoListeningTime, NoMicrophone). The server (DiagnosticsController.isRealError) also now ignores those titles from older apps. Mac: check whether its banners report by title the same way.
- A second launch now asks the running copy to show itself (named event Local\InterviewCopilot_Show), so a window hidden by phone only can always be brought back. Mac: reopening the app from the Dock should do the same if phone only can hide every window there.

## 2026-11-07: bug round 18, local security (Windows, local, not released)

- The two named pipes that carry mic and system sound to the engine were created with default security
  (Everyone and Anonymous can read). Now PipeOptions.CurrentUserOnly (NativeAudioFeed.CreateEnginePipe).
  Mac: check any local socket, FIFO or file the Mac app uses to pass audio or transcript to the engine is readable
  by the current user only (0600 / user only), not world readable in /tmp.

## 2026-11-07: round 20, screens and shortcuts (Windows, local, not released)

- Space counts as typing in ANY editable field of any app window (the Windows list missed the pay box: spaces were swallowed and a pause started listening). Check the Mac's field list the same way.
- A plain Space within 1 s of the previous Space is typing (indenting code with "Space works in any app" sent charged answers). Ctrl+Alt+Space always toggles.
- Compact answer window: lines inside a code fence keep their indentation even when the answer has bullets (they were trimmed). Check the Mac overlay's formatter.

## 2026-11-07: round 22, checking the Windows changes together (Windows, local, not released)

- Round 20's "quick second Space is typing" rule now applies only when another app is in front. Inside Replysis a quick second press (stop, then interrupt the answer) works again. If the Mac copies round 20, copy this limit too.
- "Microphone found", "Nothing heard yet" and "Your minutes are almost over" banners are no longer reported as app errors (they counted toward the outage email). Check the Mac does not report information banners as errors.

## 2026-11-07: sign-in window names for screen readers (Windows, local, not released)

- Bug round 32: the Windows sign-in email and password boxes and the close and show password icon buttons now carry AutomationProperties.Name, and the show password name follows its tooltip. Nothing visible changed. Mac: check the sign-in fields and icon buttons have accessibility labels (VoiceOver), and that the sign-in sheet scrolls on a short screen.

## 2026-11-07: local sessions stay with the account that recorded them (Windows, local, not released)

- Local session files sat in one folder per OS user and Sessions listed all of them, so a second Replysis account on the same login saw the first account's transcripts.
- New session headers end with ` | acct <16 hex>`, the first 8 bytes of SHA256("replysis-session:" + uid). Sessions lists a file only when its tag matches the signed-in account; untagged older files stay listed. Mac: check whether its local sessions folder has the same problem.

## 2026-11-07: refresh date from the server (Windows, local, not released)

- The credits reply now carries "refreshesAt" (ISO UTC) once the server is deployed. Windows shows it in the answers window instead of guessing the 1st of next month (a monthly subscription refills on its renewal day). Mac should do the same if it shows a refresh date; fall back to the old guess when the field is missing.

## 2026-11-07: a crash reaches admin even when the app dies first (Windows, local, not released, bug round 39)

- A fatal crash on a background thread now waits up to 2 s for its crash report (it was fire and forget, so it was nearly always lost), and writes crash.flag.
- On the next launch, if crash.flag exists, the app reports Problem "previous-run-crashed" once and deletes the flag. Before, crash.flag was written but never read.
- Mac: check whether a crash on the Mac app reaches the diagnostics endpoint before the process exits, and whether anything reads a crash marker on the next launch.

## 2026-11-07: bug round 40, freeze watchdog and close wait (Windows, local, not released)

- CloudSessionSync.SyncTurnAsync: every await is ConfigureAwait(false). Closing waits on its gate from the UI thread, and the sync needed the UI thread to continue, so close always burned its 3 s and the last turn never synced. Mac: check any close-path wait on a task that resumes on the main thread.
- New FreezeWatchdog: background thread posts a no-op to the dispatcher every 2 s; over 10 s unanswered logs once (last log source tag only) and writes freeze.flag; on recovery reports ui-freeze-10s-minor / ui-freeze-30s / ui-freeze-60s; next launch reports previous-run-froze if the flag is still there. DebugWindow.LastSource holds the last log tag. Mac could do the same with a main-queue ping.

## 2026-11-07: round 41 regression review fixes (Windows, local, not released)

- Freeze watchdog: a laptop sleeping with Replysis open was reported as a 60 s+ freeze on waking (counts toward the outage email). The watchdog now treats a long gap between its own ticks as sleep and drops that wait; a freeze already noticed when the computer slept is dropped and its freeze.flag removed. Mac: if you add a freeze watchdog, use the same gap rule.
- Sign out now also forgets the server's refresh date (UserSession.RefreshesAt), so the next account never sees the previous one's refill date.

## 2026-11-07: a size refusal no longer switches answer compression off (Windows, local, not released)

- The app gzips the answer request and, if the server answers 400, 415 or 501, sends it once plain and turned compression off for the rest of the run. But the server also answers 400 when it rejects the question itself (over its size limit), before any charge, and then the plain copy is refused too. One oversized question therefore made every later question upload twice the bytes for the whole session.
- Now compression stays off only if the plain copy got through (RequestCompression.CompressionWasTheCause). Mac: check whether the Mac app compresses requests and has the same fallback.

## 2026-11-07: a long question keeps its end (Windows, local, not released)

- PromptBuilder caps the question at 4,000 characters. It kept the start and cut the end, so a long brief read out by the interviewer reached the model without its final sentence, the actual question. It now keeps the end, marked "[earlier part cut]", for the question sent and the history. Mac: check how the Mac app caps a long question.

## 2026-11-07 round 53: Telugu in the language picker could never listen (Windows, local, not released)

- Settings offered "Telugu (Sarvam AI)", which needs a Sarvam key that no customer can enter, so the engine exited at once and the app blamed the antivirus. Removed from the picker; a saved Sarvam language with no key now starts the engine in English (LanguageRules.EngineLanguage). Mac: check whether its picker offers Telugu or another Sarvam language and whether a key can be entered.

## 2026-11-07: round 55 fixes from the independent review (Windows, local, not released)

- Listening report kept for next time only when the connection never opened (or DNS failed), or on 401, 429, 502, 503. Not on a reset after sending and not on 504: the server may have counted them already (double charge). Check the Mac's kept-minutes rule.
- Closing stops the freeze watchdog and deletes freeze.flag first, so a slow close is never reported as previous-run-froze.
- The cloud session sync always starts on a background thread, and the token refresh has ConfigureAwait(false) on every await, so closing never waits the full timeout for it.
- Unreported listening seconds are tagged with the account they were heard under; another account (or a guest) starts at zero and kept minutes are dropped if the account changed while the report was out.

## 2026-11-08: engine pipe test fits the GitHub build machine (Windows test only, no app change)

- The 1.0.53 build stopped at the pipe access test: on GitHub's build machine (an administrator account) Windows also lists SYSTEM, Administrators or the logon session on a current-user-only pipe. The test now accepts those and still fails on any other ordinary account or on Everyone and Anonymous. No app or engine code changed. Nothing for Mac.

## 2026-11-16: the no microphone report says which inputs the computer had (Windows engine, local, not released)

Office desktops reported "No microphone on this computer" and nobody could tell whether the computer really had none
or a real microphone was skipped by the filter (loopbacks, Stereo Mix, mappers, DirectSound). When no microphone is
found the engine now prints one line, ">>> INPUT device list: <name> (<api>, <why>); ...", where why is mic, loopback,
mapper, not a mic or directsound. It goes in the problem report's detail, so admin shows it. Device names only, cut
to 175 characters. Mac: when the Mac finds no microphone, put the input names it saw (and why each was skipped) in
the same report.

## 2026-11-14: the Windows app has the activity diary too (Windows, local, not released)

- Owner approved, "only to see problems or issues users face and fix them; we never take users' data or passwords". The Mac already has its own diary; this is the Windows one, same endpoint and body: POST /api/v1/activity, Bearer Firebase ID token, the presence ping's X-App-Platform and X-App-Version headers, {"events":[{t, session_id, app:"windows", v, event, props}]}, at most 200 a request. 204 stored; 401 refresh once and retry; 413 smaller batches; 404, 429, 5xx and offline kept for later. Every 10 s when there are events and at quit (1.5 s cap), background only, only while signed in. Unsent events wait in %LOCALAPPDATA%\InterviewCopilot\activity-diary.json (5,000 max, oldest dropped). A Debug build sends only with REPLYSIS_DIARY=1.
- Props are fixed labels, numbers and true/false only. ActivityDiary drops any value with a space or longer than 40 characters, on the way in and again in the sender; a CleanerTests check fails if it ever lets one through or if a call passes text, a transcript, a resume, an email or a device name.
- Events sent: app_opened (os, cpu_arch), app_closed (reason quit|update), app_crashed_previous_run (running.flag written at start, removed on clean exit), signed_in (method email|google), signed_out (why user|refused), sign_in_failed (kind, e.g. google-e6-500 or invalid_login_credentials), interview_started, interview_finished (minutes, answers), back_to_setup, listening_started (mode), listening_stopped (why user|idle|finish|error; Auto's pauses between questions are not stops), mode_changed (to, via menu|shortcut|setup|phone_only), window_changed (to full|compact, via menu|shortcut), menu_opened (which profile|mode|compact_mode|saved_resumes), button_clicked (id copy|copy_code|clear|new_session|finish|setup|start|read_screen|read_region|mic|settings), setting_changed (name, value; switches and fixed choices from saved settings), screen_read_requested (via f7|f8|f9|button), answer_shown (ms_to_first_words, ms_total, source voice|screen|phone|typed, words), answer_copied, answer_scrolled, turn_ignored (why candidate|echo|greeting|filler), problem_shown (kind, the same kinds as client-error reports, once a minute per kind), notice_shown (kind), update_checked (result none|found|downloaded|failed, to_version), audio_output_changed / audio_input_changed (type speakers|headphones|bluetooth|other, when the Windows default device changes), speech_connected (ms), speech_dropped (why offline|engine_exit), speech_reconnected (ms).
- Not sent on Windows: permission_asked / permission_result (a Windows desktop app never asks for the microphone; a blocked microphone shows up as problem_shown mic-blocked). Mac: compare names and props with yours so the admin view reads both the same.


## 2026-11-16: diary sending fixes from the review (Windows, in 1.0.54)

- A refused sign-in (revoked account, or 401 after one forced refresh) now pauses the diary for 10 minutes. Before, every 10 s tick asked the token service twice and posted again, forever. Mac: check your sender does not do the same.
- Signing out waits up to 5 s for a send in progress, sends with the old token, then drops whatever is left from that account. Before, a send in progress made it give up and the leftovers went out under the next person's sign-in. Mac: check the same.
- speech_dropped and speech_reconnected are recorded at most once a minute each, so a flapping connection cannot fill the per-run cap.

## 2026-11-29: "And what is X?" gets the definition answer (Windows, local, not released)

Owner's live test: "And what is the Java?" came back as one resume line, "Java is the primary language I code in, using
Java 17 for all backend services", with nothing about what Java is. The definition rule only matched a question that
starts with "What is" (or "Tell me what is", "Can you explain what X is"); the leading "And" is kept on purpose for
follow-up merging, so the question fell to the general rule. The definition lead-in now also accepts a joining word
first: "and", "also", "but", "then". "And what is Kafka and how have you used it?" is still not a definition.
Mac: if your PromptBuilder.swift has the same lead-in pattern, allow the same joining words in front of it.

## 2026-11-29: Auto asks for the answer at the first end signal (Windows + backend, local, not released or deployed)

Auto used to wait for its short confirmation (250 ms after the speech service's early "they stopped") and only then
send the question, so the answer's own trip (about 0.4 s) came after it. Now the request goes out at the early signal
with header X-Answer-Hold: <random id>. The server makes the answer and holds it, writing nothing, until the app sends
POST /api/v1/interview/ask/go with the same id (and the same sign-in). When the confirmation passes and the question
is byte for byte the request already made, the app sends go and reads that answer; anything different and it drops it.
A hold with no go for 3 s ends with nothing written and the charge refunded (not counted as a failing answer). Signed-in
people only; never for guests, screen questions, canned replies or continuations. The app asks early only after the
warm-up ping (HEAD /api/v1/resume/status) returns header X-Answer-Hold, so an older server is never asked early.
Why held on the server rather than cancelled by the app: writes into a connection the app closed can succeed for a
round trip, enough to pass the 120 characters that count a cut-off answer as delivered, so cancelling could charge.
Mac: if Mac Auto has the same confirmation wait, the same two calls apply (header on /ask, POST /ask/go), and only
after seeing X-Answer-Hold on the status ping.

## 2026-11-29: Story bank, hybrid search over the candidate's own stories (Windows, local, not released)

Setup has "Your stories" under Resume: a window where the candidate writes real projects, conflicts, failures and wins
(title + up to 2,000 characters, at most 60; import from PDF, Word or text splits at blank lines, a short line above text
becomes its title). Saved encrypted (DPAPI, like saved resumes) in %LOCALAPPDATA%\InterviewCopilot\story-bank.json.
For each question the one story that fits (a second only if it fits nearly as well) goes into the user message above the
QUESTION as "YOUR OWN STORIES ... verified facts", only for behavioural, situational, intro, why-role, weakness, technical,
general and follow-up questions. Search = dense meaning + sparse theme words: minishlab/potion-base-8M static embeddings
(MIT, 8-bit copy in Assets/storybank, 7.7 MB; average of word piece vectors, per sentence and whole story) at 0.5/0.5,
plus 0.45 x cosine of 16 interview-theme word families; threshold 0.32. 18 of 18 right on the test set, 0.04 ms a search,
offline. With a story, behavioural answers are 1-2 short paragraphs told only from it, and the story block forbids
supplying causes, findings, tests, tools, numbers or team details it lacks (measured on the live model: without that it
invented them). Mac: the tokenizer must be BERT uncased WordPiece exactly; tests/CleanerTests/storybank-golden.json has
reference ids and vectors to match. Same block text and weights so both apps answer alike.

## 2026-11-29: plainer, shorter answers; three small turn fixes (Windows, local, not released)

Owner: "no AI generated answer and not tough answer, just human expert". Measured on the live model with 8 interview
questions: spoken parts ran 64 to 170 words (median about 110), dense with tool names; now 68 to 119 (median about 90).
Length targets: technical 60 to 90 words (about 20-30 s), stories 30-40 s, behavioural 2 short paragraphs (90-120
words), definitions 3 or 4 short sentences; at most one technical term a sentence, never a list of tools; "give the one or
two specifics that matter, not every one you know". MORE TO SAY lines are 3 to 10 word topics ("How we handled retries"),
never "I could..." sentences. Fixes from the real-audio speed test: "What is Kafka used for?" is not a definition (the
answer opened "Kafka used for is..."); a question ending on a preposition with a question mark and a question opening
("used for?", "work with?") is finished (it waited 0.65 s as unclear); a stray "I" from the room in front of a capitalised
question word is dropped ("I Why do you want to work here?"). Mac: same wording and the same three rules.

## 2026-11-29: unclear speech near the microphone is dropped (Windows engine, local, not released)

Owner talked Telugu to a friend mid-session and saw it as English words. The engine now reads Flux's word confidences
(TurnInfo "words"[].confidence) and, for turns labelled candidate (microphone) only, drops a turn whose average is under
0.62 while an interview is going on (an interviewer turn ended in the last 10 minutes) or under 0.45 when practising
alone, where the microphone is the question. It judges once a turn has 4 words (2 at its end); the words are taken off
screen (latest.txt rewritten without them) and the rest of that turn is ignored. The interviewer's computer audio is
never dropped. Logs ">>> TURN CONF 0.xx words=N src=..." for every finished turn and ">>> TURN DROPPED: ..." (numbers
only, no words). REPLYSIS_ROOM_CONF overrides the floor (0 turns it off); an environment variable, not a flag.
Measured: clear English 0.98 to 1.00 (TTS through speakers, 10 turns). The Telugu side has NOT been measured yet (no
sample), so 0.62 / 0.45 are reasoned, not tuned. Mac: if your engine uses Flux, the same fields and rule apply.

## 2026-11-29: "Can you hear me?" and other call checks are never answered (Windows, local, not released)

At the start of a call, before the interviewer has spoken, the candidate's own microphone speech is treated as a question,
so "Can you hear me?" was answered. AutoTurnRules.IsCallCheck: can you / everyone hear or see me, am I audible / clear /
on mute, is my audio / voice / mic / screen okay, can you see my screen, you're on mute / breaking up, is this working,
with greetings and "sir / now / okay" around them. Never a question whoever says it. A call check in front of a real
question is dropped like an acknowledgement, so "Can you hear me? Great. Tell me about yourself." is still answered.
Similar real questions stay questions ("Can you see yourself in this role?", "Do you see any risk in that design?").
Mac: same phrases and the same rule.

## 2026-11-29 (overnight round 1): saved stories can no longer be wiped by opening the stories window early

The stories window showed what was in memory. Opened before the saved stories had finished loading at start (or after a
load that failed), it showed none, and closing it saved that empty list over the real file: a test left 0 of 2 stories.
Now StoryBank.Save is refused until the saved stories have been read (StoryBank.IsLoaded / WhenLoaded), the window waits
for them ("Loading your stories") and saves only when something was changed in it, and a story file that cannot be read
is renamed story-bank.unreadable-<time>.json instead of being overwritten. Mac: if Mac gets the story bank, same three rules.

## 2026-11-29 (overnight round 2): real interviewer lead-ins and stutters cleaned before the question is judged

Thirty real phrasings were run through NormalizeInterviewerQuestion; nine came out broken: "Next one is, what is a
deadlock?" -> "Is, what is a deadlock?", "Let me ask you this: what is CAP theorem?" -> "This: what is...", "What's what's
the time complexity of quicksort?" -> "What is what's the time..." (and a nonsense definition term), and "like,",
"yeah so basically", "my question is", "Hmm,", "Next," and a mid-sentence "uh" were kept, so "what is X" missed the
definition voice. Now hesitation sounds (uh, um, uhm, erm) go wherever they are, a word said twice in a row is said once,
and the lead-in list covers yeah/yes/hmm/basically/actually/I mean/sure/perfect/great/thanks/my question is/the question
is/here's my question/let me ask you this/quick question, with "Next," and "Like," only when followed by a comma. "And"
still stays for follow-up merging. Mac: same list and the same two clean-ups.

## 2026-11-29 (overnight round 3): experience answers stop inventing titles, durations and figures

Measured on the live model with no saved story, 8 experience questions: answers claimed "I was the technical lead" and
"I led the redesign" for a candidate whose facts say no such thing, and invented "a release window of two weeks", "dozens
of payment flows", "within a week", "reduced the number of bugs during the first week" and "thousands of transactions
per second". Now the shared rules say never invent durations, deadlines or team sizes, and never claim to have led,
managed or headed anything or a title like lead unless the facts say so; the behavioural format says build the example
from the facts' roles and keep it general where they are silent, with [your number] for a figure; the strengths format
bans throughput or scale figures. After: no leadership claims and no exact invented figures in the same questions; a
vague "a few weeks" can still appear. Technical answers unchanged. Mac: same wording.

## 2026-11-29 (overnight round 4): the interviewer is heard on the device the meeting plays on, not only the default

System audio was captured from Windows' default output only. Proved on a real PC: questions played on the laptop speakers
while the default was another device were not heard at all, which is what happens when Zoom or Teams is set to a headset
or Windows has a separate default communication device: the interviewer unheard, and the candidate's own microphone
answered all interview. NativeAudioFeed (loopback) now checks every two seconds which output devices have an active
audio session from a meeting app (Zoom, Teams, Webex, Slack, Discord, Skype, RingCentral, BlueJeans, GoTo, WhatsApp,
Telegram, and browsers for Meet and web Teams) and listens there (MeetingAudio.ChooseLoopback: stay on the current device
while the meeting plays there; else the default if it plays there; else the loudest). Back to the default only after the
meeting has been gone 20 seconds, so a browser call that drops its stream between sentences does not cause restarts.
After the fix the same test heard all 4 questions. Mac: macOS routes per app too; if Mac captures only the default
output, the same gap exists.

## 2026-11-29 (overnight round 5): Auto asks as soon as a finished question settles, not only at the end signal

The real-audio test showed asking at the speech service's early end signal was used on only 2 of 8 questions: the
signal often lands after the app's own short wait is already over. Since the server holds an early answer until go
(free if the speaker carries on), Auto now also asks when the question has a question mark after a question opening, is
not a continuation, and has not changed for 150 ms (AutoTurnRules.ShouldAskBeforeSignal). Same 8 spoken questions:
early request used on 7 of 8, none wasted; end signal to first answer word median 499 ms (old way) -> 276 ms; in half
the questions the first word appeared before the spoken question had finished playing. Mac: same rule once Mac has
the hold-and-go calls.

## 2026-11-29: fixes from an independent review of today's code (Windows app + engine, local, not released)

- Stories window: the typed title was never stored (every story saved untitled) and a deletion was never saved; nothing
  can be added while saved stories are still loading. Covered by a test that types, saves and deletes like a person.
- Early ask: not made with fewer than 3 answers left (an unused one is charged until refunded, and could hold the last
  answer), at most 5 a minute and 1 a second (server allows 12 answers a minute); a go that gets 404 is retried twice
  150 ms apart (the go can overtake the early request on a slow line); an answer interrupted while saying go closes the
  early connection (left open it would stream in full and be charged).
- "Are you looking for?" is no longer finished: only what/who/which/where questions may end on a preposition.
- Lead-ins: "Thank you for that." goes whole, "Yes or no," keeps its yes, "What is a for loop?" is a definition again.
- Meeting audio: a meeting app outranks a browser (Zoom on a headset while a browser plays on the speakers), and the
  audio objects checked every two seconds are released.
- Engine: the dropped-turn marker is tied to its connection (Flux restarts turn numbers on reconnect, so a stale marker
  could swallow a real turn), and a dropped turn that the interviewer's computer audio joins is no longer dropped.
Mac: same rules where Mac has the same features.

## 2026-11-29: admin page reports for the new features; room speech in front of a question trimmed (Windows + engine)

- Activity diary (admin App activity shows any event, no website change): answer_shown gains story (true/false: a saved
  story was in the prompt) and early (true/false: the early request was used); turn_ignored gains why=callcheck and
  why=unclear (engine dropped unclear microphone speech, once a minute); new audio_followed_meeting (to=meeting_device
  or default) and stories_saved (count). Labels and numbers only, never words, titles or device names. Checked the diary
  is live: 50 batches from 5 users on 1.0.54 this week, including problems (out of answers, wrong password, stealth
  refused, nothing heard).
- Engine: a run of at least two words under 0.6 confidence at the start of an interviewer turn whose rest averages 0.85
  or more is trimmed (_trim_unclear_lead). Real case from the re-test: "From Cerro Lindo, Villanuelle del Segnolli
  patchabo What is the difference between a process and a thread?" (someone talking near the mic, then the question,
  one turn: 0.83 overall, garbled run about 0.59). Logs ">>> TURN TRIMMED: n unclear words...".
- Early ask: the one-a-second limit is gone (it blocked a second try after a 40 ms drop); at most 6 a minute.
Mac: same diary names and props; same trim if Mac's engine uses Flux.

## 2026-11-29: the resume's pieces of work are searchable like stories (Windows, local, not released)

Most people will never type a story. StoryBank.SetResume (on every resume change, off the UI thread) turns the resume's
bullet points (a PDF-wrapped bullet joined back, each under the heading above it; without bullets, longer past-tense
sentences) into stories; a typed story always comes first, the resume is searched only when none fits. Its debugging
theme words now include how resumes say it (fixed, leak, crashed, heap dumps). Live model, same detailed resume, 5
experience questions: with a detailed resume the model already used real bullets; with resume stories the disagreement
answer went from 117 words with invented details to 74 words that stick to the resume line, the rest about the same.
All 18 earlier search cases still right. Mac: same if Mac gets the story bank.

## 2026-11-29 (overnight round 7): screen share hiding reports, false alarms removed and Windows 10 refusals explained

Real reports from 21 days: 8 Windows 11 customers sent "hiding refused" for SysHeader32 and SHELLDLL_DefView (err 87).
Those are the file dialog's column header and file list. The file dialog hook hid every window that appeared, children
included, and Windows refuses a child window on its own with err 87 (proved with a hidden test window); the child is hidden
with its dialog anyway. Now the hook, like the guard, only asks for top-level windows of the app that have an area
(WindowStealth.IsHideable), and a refused child is never reported.
Separately, all 3 Windows 10 customers (Intel HD 520 and 620) are refused for the main window with err 8, black box too,
and no Windows 11 customer is. The cause is not proven yet. The report now goes once per kind of window (one laptop sent
the same one three times a run) and, for a window that shows answers, says what two hidden test windows got (plain and
see-through), whether it is a remote session and whether drawing is in software, so the next report tells a computer
that refuses everything from one that refuses only the see-through glass. Mac: nothing to do (no display affinity).

## 2026-11-29 (overnight round 8): problem reports say whether speech recognition was working

All 14 "nothing heard" reports from customers (2026-11-04 to 26) carried the same thing: the last 40 log lines, every one
a mic level ("MIC SIGNAL DETECTED: amp=..." or "mic ambient amp=..."), which the engine prints several times a second.
The lines that explain the problem (the speech connection, ONLINE or OFFLINE, whether anything was recognised) were pushed
out, so no report could say why. ClientErrorReporter now counts mic levels, recognised pieces (their length only, never the
words) and turns, adds one line "HEARD SO FAR: mic loud N times, quiet N, loudest N, last N; N partial and N final
transcripts, N turns" to every report, keeps STATUS lines, and starts the counts again when the engine starts. Mac: same
idea if the Mac reports carry an engine log tail.

## 2026-11-29 (overnight round 9): notice period never invented; weakness answers short and real

Live model, the app's real prompts, a candidate who never gave a notice period: "What is your notice period?", "When can
you start?" and "How soon can you join us?" got "I can give two weeks notice, could start the week after" in 3 of 4,
copied from the example in the Availability format. In India a notice period is often 30 to 90 days, so that is a false
promise read aloud, and the locked facts then repeat it. PromptBuilder.AvailabilityReminder now decides in code: with a
notice period or start date from Settings the model gets the candidate's own sentence ("My notice period is 60 days, and
it can be bought out", 4 of 4 exact); with none it says "My notice period is [your notice period]" (4 of 4).
Weakness: the old format ("2-3 SHORT paragraphs ... Casual: 'honestly, I used to...'") gave perfectionism in 4 of 4, each
opening "Honestly, I used to", up to 143 words, with invented proof. Now one paragraph of 60 to 90 words, an ordinary real
weakness, no perfectionism or "working too hard", no "Honestly" opener, no invented events or results: 64 to 78 words, 4
of 4. "What is one area you are working to improve?" (and areas for improvement, skills you are working on improving) is
now the weakness question; it was answered with an invented latency project. Improving a system or process is not.
Mac: same wording in the Mac prompt builder, and the same code check for notice period and start date.

## 2026-11-30: Windows 10 can hide Replysis from a screen share again (Windows only)

Every Windows 10 customer so far (3 of 3, Intel HD 520 and 620, 2026-10-23 to 11-29) had the main window refused with
err 8 at every start, black box too, so a screen share showed Replysis with stealth on. On those same laptops the sign-in
window, the only window that is not layered, was hidden with no refusal, and no Windows 11 customer was refused. WPF's
AllowsTransparency makes a layered window, and Windows 10 will not hide those.
SeeThroughWindow: on Windows 10 (build below 22000) the glass windows (main, answer, settings, stories, credits, update,
region capture, confirm dialogs) and the four menus (profile, saved resumes, mode, Compact mode) are ordinary windows,
and the compositor draws the see-through part (clear WPF background plus blur behind an empty region: no blur, no frame,
no shadow). Proved on screen (GlassModeTests with REPLYSIS_TEST_GLASS_SCREEN): the same glass over a coloured backdrop
is pixel for pixel the same both ways, for windows and menus, and the new way accepts hiding. The real app in the new
way looks the same as today. Windows 11 keeps the layered way. REPLYSIS_GLASS_MODE=compositor or layered chooses by
hand. Still layered on Windows 10: tooltips and the settings drop-down lists. Needs a real Windows 10 laptop test before
release. Mac: nothing to do (no layered windows).

## 2026-11-30: technical answers stay spoken and honest; weakness answers fit the person

Live model, the app's real prompts. "How do you reverse a linked list?" came back 183 and 201 words in 2 of 3 runs, with a
Java code block and an invented audit story. "Where it sits in your own work" grew into specifics no resume gave: Redis
"AOF mode so each order update is safely recorded", "I've seen G1 pause", "HashSet when processing order IDs". The
Technical format now says three or four sentences, never over 90 words, no code block unless the interviewer asks for
code, and the own-work clause has one shape ("I use it in the payment services") with no setup, mode, option or story.
After: 8 of 8 at 56 to 89 words, no code, no invented setup.
Weakness: banning perfectionism by name still gave it in other words to 12 of 12 answers across a backend engineer, a
frontend developer, a data analyst and a fresher; listing three habits as examples gave the first one to all 12. An
example in the prompt is copied. PromptBuilder.WeaknessReminder now picks ONE kind in code from the start of the
candidate's resume (StableIndex, FNV hash, the same on every computer): a skill gap next to their own work (twice in the
list), raising problems late, taking on too much, estimating too low, or leaving documentation to the end. After: each
person kept one kind across asks (backend: estimates; frontend: backend API design; analyst: estimates; fresher:
documentation), 54 to 76 words, no perfectionism. Mac: same two wordings, and the same hash so a person gets the same
weakness on both apps.

## 2026-11-30: Windows 10, the last layered windows: tooltips and drop-down lists (Windows only)

After the glass windows and menus, two kinds were still layered on Windows 10, so they would show in a screen share.
Tooltips: WPF always makes their window layered, with or without a shadow (checked on screen in GlassModeTests), so
Windows 10 cannot hide them. SeeThroughWindow.BlockTooltipsWhileHidden: on Windows 10 with stealth on they do not open
(a class handler on ToolTipOpening); with stealth off, and on Windows 11, they work as before. Drop-down lists: the
DarkComboBox template's Popup sets local:SeeThroughWindow.SeeThroughPopup="True" and is drawn like the menus on Windows 10;
checked on screen that the real list is not layered and accepts hiding. Mac: nothing to do.

## 2026-11-30 (round 10): checks only, nothing to port

A customer's "No answer was returned" (22 Nov) matched a charged 64-token answer on the server: the empty-answer [DONE]
bug fixed on the server on 23 Nov (6c98d85); no report since. GlassModeTests now also checks that fading a window out
(the screen read's fallback when hiding fails) works the Windows 10 way. Mac: nothing to do.

## 2026-11-30 (round 11): follow-up questions sound like the candidate and stay short

Live model, the app's real prompts, follow-ups after a Kafka answer. "How big was the team?" got "I don't have a specific
number for the team size", which no candidate says about their own team; "give me an example" got "I designed the Kafka
topic" and "I added logic to compute the partition", which the resume never says; "Can you elaborate on that?" ran 138
words; "And what are the trade-offs?" was defined like a term ("Trade-offs is that...", 104 words).
Fixes in PromptBuilder: the rule above every question now says never claim not to know a detail of the candidate's own
work (leave "a team of [your number]") and say "we" for any choice or design the facts do not credit to them; the
FollowUp format is one paragraph of 50 to 90 words going one level deeper, with nothing new about the candidate's own
work beyond the facts; DefinitionTerm refuses trade-offs, benefits, drawbacks, downsides, alternatives, risks,
limitations, challenges, pitfalls (with or without "of X"). After: team "[your number] engineers", project length
"[your number] months", "we chose Kafka", follow-ups 52 to 88 words, trade-offs 67 words; the standard eight questions
unchanged. Tests: 9 follow-up phrasings are not terms; "What is Kafka?" still is. Mac: same three changes.

## 2026-11-30 (round 12): Indian English interview phrasings reach the right kind of answer

Startup was checked first (real app, real log): window, engine and speech online within 1.5 s, no errors; the bundled
engine's source id matches the committed engine. Then 20 common Indian English phrasings through the classifier; five went
to the wrong kind of answer. "How much experience you have in Spring Boot?" was a SALARY question (its "how much");
"Can you just walk me through your resume." was yes/no ("just" broke the polite-request match); "Tell about yourself"
was not the introduction; "Explain the architecture of your project", "roles and responsibilities", "the flow of your
project" were Technical, whose format explains a concept and forbids describing one's own setup; "What is meant by
polymorphism?" and "the use of static keyword" became the terms "meant by polymorphism" and "use of static keyword".
Fixes in PromptBuilder.DetectType and DefinitionTerm, plus IsOwnWorkQuestion with its own format (60 to 100 words from
the facts only: no other tool, cloud service, protocol or earlier job; the live model had named AWS IAM and Parameter
Store). The Intro format's "one line connecting the earlier background" now applies only when the facts give one.
Live model after: experience 36 words from the resume, resume walk-through 73, roles 74, architecture 71 to 81 with only
resume tools, polymorphism defined as polymorphism. Mac: same classifier and format changes.

## 2026-11-30 (round 13): short screening questions get honest one-line answers

23 Indian HR screening fragments ("Current CTC?", "Notice period?", "Total experience?") are all treated as complete
questions by Auto mode, so they are answered. On the live model three answers were wrong. "Highest qualification?" got
"a bachelor's degree in a technical field" for a resume with no education (invented). "When did you join your current
company?" was Behavioral (its "when did you") and came back 94 words with an invented onboarding story. "Current CTC?"
sometimes got the expected-pay reply ("I'm flexible and would like to consider the role's scope").
Fixes in PromptBuilder: the rule above every question now covers names and dates too: a degree, college, employer, city
or year the facts do not give is [your degree], [your college], [your company], [your city] or [year]; "when did you
join / start / graduate / finish / leave..." is not a story (Behavioral keeps "when did you last disagree"); the Salary
format answers current pay in one sentence with [your number] unless the facts give it. After: "My highest qualification
is [your degree]", "I graduated from [your college]", "I started at my current company in [year]", "My current CTC is
[your number]" (2 of 2), expected CTC unchanged; with a full resume the real degree, college, year and employer are used.
Mac: same three changes.

## 2026-11-30 (round 14): MORE TO SAY lines show bullets, never dashes

Checked first: the fill-in gaps added tonight ("[your number]", "[your degree]") show as written in both windows (plain
text, nothing treats brackets as links). Then, across all 40 live-model runs from tonight, 480 of 525 MORE TO SAY lines
began "- " and 21 "* ", whatever the prompt said ("never a hyphen and never an asterisk"); both windows showed them as
written, a column of dashes the owner reads as machine-made. MainWindow.CleanAiOutput now turns a list line's leading
"-", "*" or "+" into "• " in prose only (TransformProseOnly), before the emphasis rule. Code keeps its own dashes and
asterisks; a minus or a hyphen inside a sentence is untouched (tests in HumanVoiceTests). Mac: the same in its cleaner.

## 2026-11-30 (round 15): compact window keeps the gap between spoken paragraphs

Checked first: AI-sounding phrases are rare in tonight's 216 live spoken answers ("solid foundation" 4, "excited about"
3); the existing word swaps cover the classic ones, so nothing was added. Then a knock-on from round 14: the compact
window's formatter takes a different path when an answer contains "•", and that path dropped every blank line, which
was meant for the gaps between bullets and also ran a two-paragraph spoken answer together. Since round 14 turns "- "
lines into bullets, nearly every answer now takes that path. AnswerWindow.FormatForReading keeps one blank line between
prose paragraphs; bullets still sit together; code untouched (tests in UiHotkeyTests). Mac: check its compact view
keeps paragraph gaps when the answer has bullets.

## 2026-11-30 (round 16): coding requests that name the problem are coding requests

Screen answers were checked first: the NOTHING ASKED marker is rewritten before it shows and the server holds the
opening, so it never streams in raw. Then coding requests on the live model: "Can you write two sum in Python?",
"Could you write binary search in Java?", "Can you implement a stack using a list in Python?" opened "Sure, here's a
simple ..." (3 of 8) and mostly had no explanation. Cause: 5 of 12 coding requests were not Coding at all. Without the
words "function" or "code" they were YesNo ("Can you ...") or General, whose formats ask for a sentence or two.
PromptBuilder.IsCodingRequest now also takes a request opening (write, implement, code, solve, reverse, sort, build,
optionally after "can you" and "please", "just", "quickly") with a known problem (two sum, binary search, FizzBuzz,
linked list, stack, parentheses, LRU cache, sorts, ...) or "in <language>". "How do you reverse a linked list?", "Can you
explain binary search?", "tech stack", "Have you implemented..." stay spoken (16 tests). The Coding format now says start
with the code block (never "Sure", "Certainly" or "Here's"), always 2 to 4 sentences after it, and a query or rows in a
table mean SQL unless another language is named (a query had come back in Java). After: 8 of 8 open with code, 22 to 50
words of explanation; 5 of 5 query requests in SQL. Mac: same classifier and format changes.

## 2026-11-30 (round 17): "How do you handle pressure?" is about the person, not the system

Live model, six situational questions. "How do you handle pressure?" was answered about traffic spikes, Kafka buffering
and CloudWatch alerts (CloudWatch not in the resume): pressure on the software, not on the person. The Situational
format now says 60 to 90 words and, for pressure, stress, deadlines, criticism, a teammate or a manager, answer about
how you work and behave, not about the software or its load. After: pressure and stress answers lead with breaking work
down, ranking by impact and keeping the team updated, no invented tools; "a teammate not contributing" now goes to a
one-on-one, then the lead or manager (it had said to raise it in stand-up). Mac: same wording.

## 2026-11-30 (round 18): candidates outside software get answers from their own field

Live model, a sales executive and a mathematics teacher, six questions each: answers stayed in their own world (HubSpot,
demos, closing; classes, exams, parents). One slip: the teacher's weakness came out as "Coding is a skill I haven't used
much" (3 of 3 runs, even after the first fix), because the skill-gap kind said only "next to their own work" and the
situational format said "the way an experienced engineer would". Now the situational format says "an experienced person
in this candidate's own field", and the skill-gap weakness kind says "in this candidate's own field ... never programming
or software unless the facts show the candidate writes software". After: the teacher's gap is statistical software (R,
SPSS), 3 of 3; a frontend developer's is advanced data-visualisation design. Mac: same wording.

## 2026-11-30 (round 19): Auto answers Hinglish questions, not Hindi side talk

Live model, six Hinglish questions ("Aapka notice period kitna hai?", "Java mein polymorphism kya hai?"): answers were
good, in plain English, with "[your notice period]". But Auto mode judged "Apna introduction do." and "Apne current project
ke baare mein batao." not complete, so they waited for Space: Auto only knew English question words, "?" and "you".
AutoTurnRules.IsHinglishQuestionToCandidate now counts a Hinglish line as a question when it has all three of a Hindi
"you" (aap, aapka, apna, apne, tum...), a Hindi question or request word (kya, kyun, kitna, batao, samjhao, do, bolo...)
and a topic word that is not everyday Hindi ("introduction", "project", "experience"). Side talk such as "Tum kya kar
rahe ho yaar", "Aap kaise ho", "Aapko pani chahiye kya" stays unanswered. 11 tests. Mac: same rule in its Auto check.

## 2026-11-30 (round 20): the technical answer's example line was copied into other people's answers

Live model, a frontend developer's resume (React, Next.js, a fintech dashboard): "I use it in the payment services" was
copied word for word from the Technical format's example (round 9), and "the payment services dashboard" appeared too,
though that resume has no payment services. Describing the clause instead of quoting it brought setup claims back (4 of
4 Redis answers said which persistence modes "we" use). The quoted shape is now one that is true for anyone: "I use it
in my current work", or the same naming a product or service the facts name. After: frontend 0 "payment" in 11 answers,
own-work lines name Next.js, Tailwind and "the fintech dashboard"; Kafka "I use Kafka in my current work"; Redis still
names a mode in 2 of 3 (mild). Also from a scan of all 296 live answers tonight: the only invented figures were timings
in words ("under a second", 2 of 296); the rule above every question now names timings and speeds. Mac: same wording.

## 2026-11-30 (round 21): never tell a candidate to claim a visa they do not have

Checked every quoted example in a teacher's and a frontend developer's real prompts for words from other resumes: none
leak, except visa words. Live model, a frontend developer with no work status anywhere: "Are you authorized to work in
the US?", "Do you need visa sponsorship?", "What is your visa status?" got "I'm currently on STEM OPT and will need
sponsorship" in 6 of 6. Said by a citizen or a green card holder that is false, and needing sponsorship is often a reason
to be turned down. Sources: the work authorization format ("answer with the status the facts do show"), the system
prompt's "nothing to add to 'I am on STEM OPT'" and a rule naming STEM OPT, H-1B and EAD.
PromptBuilder.WorkAuthorizationReminder decides in code: a status from Settings is said as given; a status in the resume
is used; with neither, "My work authorization is [your work status]" and no visa or sponsorship claim. The examples no
longer name a visa ("Yes, I am open to relocating"; "what a visa or work permit allows"). After: 6 of 6 "[your work
status]"; with "F-1 STEM OPT until 2027" in the resume, the answer says exactly that. Mac: same decision and wording.

## 2026-11-30 (round 22): screening answers follow the setup panel, relocation included

Live model with the setup panel filled (expected 14 to 16 LPA, one offer at 13 LPA, Hyderabad or remote, full time,
60 days notice): expected CTC, offers, location, work type and notice period were all said exactly; current CTC (not
given) was "[your number]". One contradiction: "Are you open to relocating to Pune?" got "Yes, I'm open to relocating to
Pune", against the candidate's own "Hyderabad or remote"; the relocation format asked for "Yes/No + openness". Now
PromptBuilder.RelocationReminder answers from the stated location: a place in it is yes, a place outside it is never a
plain yes ("I'm looking for Hyderabad or remote, and I'm open to discussing it for the right role", 2 of 2). The system
prompt's "nothing to add" example is now "My notice period is [your notice period]" (a copied example cannot be false).
"Is your notice period negotiable?" may only answer from what was entered, else "check with my current employer"; it
still adds "I can be flexible" 1 time in 2. Mac: same.

## 2026-11-30 (round 23): "That's all from my side" ends the interview with a thank-you, never an empty answer

Live model, greetings and closings. "That's all from my side." came back with no answer text 1 time in 3 (the model's
own reasoning: "respond with no answer because it's just closing ... output nothing"), and "That's it from my end." as
the bare heading MORE TO SAY; the app shows both as "No answer was returned" at the very end of an interview. Cause:
these phrasings were General questions (with MORE TO SAY asked for), not closings; "we'll get back to you" already gets
the app's instant local thank-you. PromptBuilder.IsInterviewEndStatement now also takes "that's all (from my side/end)",
"that's it from my side/end", "nothing more from my side", "those were all my questions", "that's all I had", "we are done
for today", unless a question or a move to something else follows (a bare "that's it" is a confirmation and does not
count). 12 tests, including "That's all from my side. Do you have any questions for me?" carrying on. Also checked:
"Hi, how are you?", "Nice to meet you", "How was your day?" already get the local reply. Mac: same phrases.

## 2026-11-30 (round 24): holds, acknowledgements and call checks get an instant reply, no charge

Auto already ignores fillers (all 10 tested). After Space, the model got them alone: "Let me check something." and "Hold
on a second." came back empty (its reasoning: "a filler, no answer needed ... output nothing"), "Okay, interesting." as
only MORE TO SAY, all shown as "No answer was returned" and each costing an answer; "Can you see my screen now?" got
"No, I can't see your screen", which a candidate would read out while looking at it. PromptBuilder.TryGetHoldResponse,
used with the greeting, small talk and closing replies (no request, no charge, not asked early): a whole turn that only
holds ("Give me a moment", "Let me check something", "I'm just taking notes", "Let me share my screen") gets "Sure, take
your time."; a call check gets "Yes, I can see your screen." / "Yes, I can hear you clearly."; an acknowledgement gets
"Sure." (a thank-you gets "Thank you."). A question after any of them still goes to the model. 22 tests. Mac: same.

## 2026-11-30 (round 25): the built-in greeting and small talk replies fit what was said

The local replies never reach the model, so no live check had seen them. One line answered every greeting ("Hey, great
to be here, really looking forward to this conversation!") and one every pleasantry ("Doing really well, thanks! Excited
to be here and learn more about the role."), so "Nice to meet you.", "Thanks for coming." and "Good to see you." were
answered "Doing really well". PromptBuilder.GetGreetingResponse(said) and GetSmallTalkResponse(said) now fit it, calmly:
"Hi, thank you for having me." / "Good morning, thank you for having me." / "I'm doing well, thank you. How are you?" /
"Nice to meet you too." / "Good to see you too." / "Thank you for having me." / "It's been good, thank you. How about
yours?" / "I am, thank you. I hope you are too." No exclamation marks, no "excited", no "Hey". 22 tests. Mac: same lines.

## 2026-11-30 (round 28): combined regression run; "Why do you want to join us?" is not about dates

A combined live run of 30 questions across every type changed tonight, checked by script for length, chatbot openers,
visa claims, copied examples, perfectionism, empty answers, code first, SQL and fill-in gaps: 28 of 30 clean, one false
alarm. The real failure: "Why do you want to join us?" was an Availability question (its "join us") and its answer ended
"My notice period is [your notice period] and I'm happy to agree a start date". Meanwhile "When can you join?", "What is
your joining date?" and "How early can you join?" were not Availability at all. DetectType now needs a timing word
("when / how soon / how early ... join", "join by / on / from / within / immediately", "joining date") and never takes a
"why" question. After: "Why do you want to join us?" 2 of 2 without the notice line; the timing questions say "My notice
period is 60 days" (3 of 3). Mac: same rule.

## 2026-11-30 (round 29): a 60 question classification sweep; no invented hobbies or company facts

60 common interview questions with the type each should get (list kept in replysis-realtest/answer-checks/type-expect.txt;
REPLYSIS_DUMP_TYPE_EXPECT prints only the mismatches): 15 were misrouted, now 3 (the design questions, left on the general
format on purpose). Fixed in PromptBuilder.DetectType: questions about the person ("What is your management style?",
"What are your hobbies?", "How do you prioritize your work?") are no longer Technical; "What do you know about our company?"
is WhyRole; story requests ("Tell me about a challenging project you worked on", "Describe a time you failed", "a conflict
with your manager", "greatest achievement", "most proud of") are Behavioral; "Give me a brief introduction" is Intro;
"Find the second largest element in an array" is Coding. Live check then found two inventions: "What are your hobbies?"
got "hiking and photography ... home automation", and with no company details "What do you know about our company?" got
"you focus on building reliable payment and order services at scale", the resume projected onto the company. Now, with
no hobbies in the resume: "Outside work, I enjoy [your hobbies]" (3 of 3); with no company details: "From what I have
read, [one thing you know about the company]" written exactly, never filled (4 of 4). 22 tests. Mac: same.

## 2026-11-30 (round 30): second sweep of 60 questions; whole words for "why this company"; career gaps never invented

A second list of 60 (answer-checks/type-expect-2.txt) had 14 misrouted, now 0; the first list is still 57 of 60. The worst:
the why-this-company rule matched "us" and "here" inside "use", "focus", "there", "where", so "Why would you use Redis?" and
"Why is there a gap in your resume?" got the why-this-company answer; it now matches whole words. Also fixed: "expected
hike" is Salary; "What is your current company / highest qualification?" are not Technical; "Tell me about the most
difficult bug you fixed" and "Give an example of when..." are Behavioral; "Can you give me more details?" is FollowUp;
"Count the vowels in a string" is Coding; "We will get back to you soon" ends the interview; "How do indexes work" and
"When would you choose Kafka over RabbitMQ" are Technical. The question cleanup turned "Thank you for your time." into "For
your time.", so the commonest goodbye was never seen as one; a thanks followed by "for" is now kept. Live check: "Why is
there a gap in your resume?" invented the reason ("family responsibilities") or denied the gap; with no reason in the
resume it now says "During that time I was [what you were doing]" written exactly (4 of 4), and "Can you explain the gap
in your resume?" is no longer the introduction. Mac: same classifier, cleanup and gap rule.

## 2026-11-30 (round 31): the question cleanup keeps a topic that begins with a filler word

20 tricky phrasings through NormalizeInterviewerQuestion: 7 lost part of the question, because a lead-in word (right,
perfect, well, now, thanks, so) was taken off even when it began the topic. "Right join versus left join" became "Join
versus left join", "Perfect forward secrecy" lost "Perfect", "Well-known ports" became "-known ports", "Thanks to garbage
collection..." became "To garbage collection...", "So, perfect squares" became "Squares", "Now that you have used Kafka"
became "That you have used Kafka". DropSpokenLeadIn now takes a lead-in off only with a pause after it, or straight
before another lead-in or the question itself (LeadInFollower: what, how, can, tell, so, okay, the, ...). The 30 built-in
phrasings clean exactly as before; both 60-question sweeps unchanged (57 and 60). 14 tests. Mac: same rule.

## 2026-11-30 (round 32): definition questions as asked in India

20 definition phrasings: "What do you mean by idempotency?" was a FollowUp ("go one level deeper on what was just said"),
"Can you define encapsulation?" was YesNo, "What do you understand by polymorphism?", "What exactly is Kubernetes?", "What
does idempotent mean?" and "Polymorphism means what?" were General with no term, and "What is called a deadlock?", "What is
the concept of multithreading?", "What is mean by API gateway?" defined "called a deadlock", "concept of multithreading",
"mean by API gateway". PromptBuilder.DefinitionTerm now also reads "what do you understand / mean by X", "what exactly is
X", "explain me what is X", "what does X mean", "X means what", and strips "called", "mean by", "the concept of"; a term
to define makes the question Technical; "what do you mean by" is FollowUp only for that / it / this; "define", "compare",
"differentiate" join the polite request verbs. Live: all six give a definition of the right term, 75 to 94 words. Both
60-question sweeps unchanged. 20 tests. Mac: same.

## 2026-11-30 (round 33): a third sweep of 40 harder turns; walk-throughs, past incidents, problem statements

Six of 40 went to the wrong kind of answer. "Can you walk me through a project you are proud of?" was the introduction
(any "walk me through" was); now only "walk me through your resume / background / career / experience / profile / journey"
or "yourself" is, and "a project you are proud of" is a story. "How did you handle a production outage in your last job?"
was General; "how did you handle / deal with / resolve" plus an outage, incident, conflict, deadline, mistake, escalation or
production issue is now a story. "How do you handle code reviews?" was Technical; how the person handles code reviews, on
call, incidents, tight deadlines, competing tasks, workload or changing requirements is now Situational. Coding: the usual
problem statement ("Given an array of integers, return ..."), a request after a lead-in clause ("For the next exercise, can
you implement an LRU cache in Java?") and "Can you optimize / refactor / fix that solution?" are now Coding. Live: the
proud project is an 87 word story, both coding tasks open with the code, code reviews is 85 words about how the person
works. Sweeps: 57/60 (the same 3 design questions, General on purpose), 60/60, 40/40. 9 tests. Mac: same.

## 2026-11-30 (round 34): the answers badge tooltip on a free account at its limit

The server keeps a hidden ceiling on the free plan (it does not refill). Once a free or trial account reached it, the
answers badge tooltip read "Free answers do not refresh." and then "You have reached this month's limit, so nothing more
can be heard until it renews.", while the banner said "Your free trial is over". MainWindow.ExplainCredits now says, for
a free account at the limit: "Your free trial is over, so nothing more can be heard. Click for plans." A paid plan at the
limit keeps the monthly wording. 3 tests. Mac: if the Mac badge has a tooltip with the monthly limit line, the same.

## 2026-11-30 (round 35): past sessions keep code answers as they were written

Sessions, Copy transcript and Export all read a saved session through SessionsPanel.ParseQaPairs, which trimmed every
answer line and dropped blank lines. A saved coding answer came back with no indentation, so Python copied out of a past
session would not run, and code and paragraphs lost their spacing. Each answer line now keeps its leading spaces and blank
lines stay; only the blank lines between exchanges are trimmed. Matching a local session with its cloud copy is unchanged
(it compares with spaces collapsed). 2 tests. Mac: if the Mac past sessions view trims answer lines, the same.

## 2026-11-30 (round 36): Hinglish questions get the right kind of answer; "What is your experience?" is about the person

Auto answers Hinglish questions since round 19, but 8 of 16 common ones went to the general format. Live model:
"Reverse a string Python mein likho" came back "Sure, here's a tiny Python function" with no spoken explanation, and
"Java mein polymorphism kya hai?" was answered in Hinglish. New PromptBuilder.HinglishForType gives the English question
a Hinglish one asks, used ONLY to choose the kind of answer (the model still gets the words as said): "X kya hai" (what
is X, "Java mein X" is X in Java), "X aur Y mein kya difference / fark hai", "X kaise kaam karta hai", "apne baare mein
batao" (introduction), "X ke baare mein batao", "koi conflict situation batao" / "ek time batao jab ..." (a story),
"X explain karo", "X Python mein likho" (coding), "kab join kar sakte ho", "kyun hire karein" / "yeh role kyun",
"kya aap ... sakte ho" (yes or no), "koi questions hain humare liye". Text with no Hinglish word is untouched. Also
English: "What is your experience?" was Technical (any "what is"); "your experience / background / profile / domain /
tech stack / skills" now join the questions about the person. Live: coding opens with the code and explains it, the
polymorphism answer comes back in English, 79 words. Sweeps 57/60, 60/60, 40/40, Hinglish 22/22. 16 tests. Mac: same.

## 2026-11-30 (round 37): Auto answers Hinglish technical questions that never say "aap"

Round 19's Hinglish rule needs a Hindi "you" (aap, apna...), a question word and a topic. Most Hinglish technical
questions have no "you": 9 of 22 common ones, heard without a question mark, were judged not complete and waited for
Space ("Spring Boot kya hota hai", "Java mein polymorphism kya hai", "REST aur SOAP mein kya difference hai", "Binary
search Java mein likho", "OOPs ke concepts explain karo", "Apne baare mein batao", "Aapke koi questions hain humare
liye"), while "What is Spring Boot" in English is answered at once. New AutoTurnRules.IsHinglishInterviewQuestion: a
shape PromptBuilder.HinglishForType knows (round 36) counts as a question; "what is X / how does X work / explain X /
write X / tell me about X" also needs a topic that is not everyday talk, so "Time kya hai", "Khana kya hai", "Ye kya
hai", "Match ka score kya hai", "Movie ke baare mein batao" are still left alone. Yes or no ("kya aap ...") stays with the
round 19 rule. Now 22 of 22 complete. 26 tests. Mac: same.

## 2026-11-30 (round 38): Hinglish questions after a spoken acknowledgement

Interviewers often say "Theek hai.", "Sahi hai.", "Bahut badhiya." or "Ab ye batao," before the question. The story shapes
in PromptBuilder.HinglishForType must open the sentence, so "Sahi hai. Ek time batao jab aapne deadline miss ki" and
"Theek hai. Koi conflict situation batao" went to the general format (2 of 14 lead-in phrasings). The lead-ins removed
now include theek hai, sahi hai, bahut badhiya, ji, hmm, good, next question, agla sawal and "ab ye batao"; and when the
whole turn matches no shape, the last sentence is judged on its own. Sweeps 57/60, 60/60, 40/40, Hinglish 35/35. 2 tests.
Mac: same.

## 2026-11-30 (round 39): the setup panel's notice and start choices are said as real sentences

PromptBuilder.AvailabilityReminder put the setup panel's choice after "my notice period is" / "I can start", and the live
model said it word for word: "My notice period is serving notice." and "I can start flexible." (twice each). Each fixed
choice now has its own sentence: Serving notice = "I am currently serving my notice period", Immediate joiner = "I can join
immediately", Notice period negotiable = "my notice period is negotiable", Flexible = "my start date is flexible", and a
length of time (1 week, 2 months) = "I can start in 1 week". Anything else reads as before ("30 days", "after 15 Jan").
Live: all six choices now answer in natural English. 17 tests. Mac: if the Mac setup panel has the same choices, the same.
Also checked, nothing to change: the speech engine's room speech filter (only unclear words in front of the interviewer's
turn are trimmed; the interviewer is never dropped) and the sign-in error messages.

## 2026-11-30 (round 40): screening answers follow the setup choices; no copied example; no empty MORE TO SAY

The block of setup panel facts (PromptBuilder.AppendScreeningPrefs) ended with an example answer, "I'm looking for C2C, and
I can start in two weeks". Live model, Full time chosen: "Are you okay with C2C?" got that line word for word, invented
start date included; an India contract setup said "I'm open to C2C". The example is gone. The block now says: lead with
the listed answer; when the question names a different option from the one listed, say the listed one plainly and never
agree to the other; only for a field with no line, say it is open. Live, twice: C2C and W2 with Full time both get "I'm
looking for a full time permanent role"; India contract gets "No, I'm looking for contract work" to full time.
Also MainWindow.CleanAiOutput now drops a MORE TO SAY heading with nothing under it (3 of 13 short screening answers ended
with the bare heading). 3 tests. Mac: same, both.

## 2026-11-30 (round 41): what the candidate says about other offers is decided in code

Live model, nothing given: "Do you have any other offers?" = "I have a few offers in process right now", "Any other offers
in hand?" = "I don't have any other offers at the moment", "Are you interviewing anywhere else?" = "I'm focusing on this
opportunity"; with "Prefer not to say": "I have other offers, but I prefer not to share details". New
PromptBuilder.IsOffersQuestion (other / competing offers, offers in hand, interviewing elsewhere, other interviews, in
process with other companies, exploring other opportunities) makes the question YesNo ("Any other offers?" was General),
and OffersReminder gives the sentence: No other offers = "I don't have any other offers right now", Have an offer in hand
= "I do have an offer in hand", In final rounds elsewhere = "I'm in final rounds with another company", Prefer not to say =
"I'd rather keep my other conversations private for now"; nothing given = start with "[your other offers]", then keen on
this role. Live: every choice says its sentence; with nothing given 8 of 8 start with the gap. 9 tests. Mac: same.

## 2026-11-30 (round 42): relocation and work status answers never agree or claim what the candidate did not say

Live model. Nothing set for location: "Are you willing to relocate to Austin?" = "Yes, I'm open to relocating to Austin",
3 of 3 (Bangalore too). PromptBuilder.RelocationReminder with no location now starts with "[your relocation answer]",
then happy to discuss the details. Work status choices were read out as labels ("Authorized, no sponsorship needed.",
"Will need sponsorship.", "Prefer not to answer.") and "H4 EAD" gained "and I do not need sponsorship". Each choice now
has its own sentence (WorkStatusSentence): US citizen / Green card = "..., so I don't need sponsorship"; H1B, H4 EAD, OPT,
CPT, TN visa, L2 EAD = "I'm on ..." / "I have ..." with nothing about sponsorship; Authorized, no sponsorship needed = "I'm
authorized to work here and don't need sponsorship"; Will need sponsorship = "I will need sponsorship"; Prefer not to
answer = "I'd prefer to share my work authorization details with HR". Free text from older settings reads as before.
Live: every choice says its sentence, H4 EAD says nothing about sponsorship. 5 tests. Mac: same.

## 2026-11-30 (round 43): the expected pay is never said as the current pay

Live model, "18 LPA" as the expected pay on the setup panel: "What is your current CTC?" = "My current CTC is 18 LPA." The
setup facts block labelled it "Pay:", and the current pay format used any figure the facts gave. Said in an interview
that is a false statement a background check catches, and it gives away the negotiation. The line is now "Expected pay
(what they want next, not their current pay): ..." and the current pay format says never give the expected pay as current
pay, otherwise [your number]. Live, twice: current CTC, current salary and "how much are you making right now" all say
[your number] (10 of 10); expected CTC and salary expectations say 18 LPA. 1 test. Mac: same.

## 2026-11-30 (round 44): a short line about the interviewer's own team is context, not a question

"Our team handles the payments platform and we are migrating from a monolith to microservices this year." is 17 words,
one short of DetectType's explanation rule (18), so it was a General question; after Space the live model answered "We've
done that before" and invented a migration with feature flags. A turn that opens with "our team / product / platform /
stack / company ..." or "we use / have / build / are migrating ..." (after so / okay), with no question mark, nothing
addressed to the candidate and no question word, is now ContextStatement. Team background followed by a question stays
the question. Live: "That sounds like a big shift...", "Sounds like a solid stack for streaming data. I've worked with
Kafka a lot in our order and payment services." Sweeps 57/60, 60/60, 40/40. 2 tests. Mac: same.

## 2026-11-30 (round 45): short follow-ups are follow-ups; an example is a general illustration

After an answer, "Why?", "How?", "Any example?", "And the downside?", "Which one would you pick?", "When would you not use
it?", "Any drawbacks?" were General. PromptBuilder now makes them FollowUp, only right after an answer and up to 9
words ("Why do you want to join us?" stays WhyRole; "What about Docker?" stays its own question). Live, "Any example?"
after a Redis answer invented the candidate's own work every time ("For a simple product-price cache we used Memcached",
then with the follow-up format "we store session tokens in Redis"). A follow-up asking for an example now has its own
format: one paragraph, 50 to 90 words, the example as a general illustration ("say an app needs...", "take a shopping
cart..."), the candidate's own work only when the facts state that exact use, never "in our" / "we" otherwise. Live, 3
runs: 6 of 6 examples are general illustrations, nothing invented. Sweeps 57/60, 60/60, 40/40. 12 tests. Mac: same.

## 2026-11-30 (round 46): Auto answers short follow-ups heard without a question mark

AutoTurnRules.IsLikelyCompleteQuestion judged "Any example", "And the downside", "Any drawbacks", "Any example from your
project" not complete when recognition dropped the question mark, so they waited for Space (the 20 second follow-up path
does not match them either). The round 45 follow-up shapes, now PromptBuilder.IsShortFollowUp, count as questions when
they have two words or more and do not open with "For example" (our own answers say it, and in Practice the candidate
reads them aloud). A lone "Why" or "How" with no mark still waits. 13 tests. Mac: same.

## 2026-11-30 (round 47): Hinglish story requests find the candidate's own stories

PromptBuilder.BuildStoryBlock searched the story bank with the words as said. With the story test set, 3 of 4 Hinglish
story requests found no story ("Koi conflict situation batao jo aapne handle kiya", "Ek time batao jab aapne colleague se
disagree kiya", "Apni sabse badi galti ke baare mein batao"), so the answer was invented while the candidate's own story
sat unused. New PromptBuilder.StoryQuery searches with the English question a Hinglish one asks (HinglishForType) and a
short list of story words in English (galti = mistake, sabse badi = biggest, jhagda = conflict, mushkil = difficult,
chunauti = challenge, naakami = failure, kamyabi = achievement, sikhaya = mentored ...), then with the words as said if
that finds nothing. English questions are searched exactly as before. 4 of 4 now find the same story as the English
question; a Hinglish definition question still carries none. Live with the resume as stories: the Hinglish conflict
request tells the resume's real platform team disagreement, as the English one does. 5 tests. Mac: same.

## 2026-11-30 (round 48): a request to change the code just given gets code

Right after a code answer, "Can you optimize that?", "Can you do it in O(n)?", "Can you make it faster?", "Can you solve it
recursively?", "Can you handle duplicates as well?" were YesNo ("1-2 short sentences") and "Now do it iteratively", "What
if the array is sorted?" were General. Live, after a Python two sum: three answers explained the hash map in words with
no code, and "Now do it iteratively" came back in Java. PromptBuilder.DetectType now makes it Coding when the last answer
had a code block and the turn (16 words or fewer) asks to change it: optimize / make / do / solve / rewrite / handle / add
/ convert ... or "what if" / "how about", never "do you / are you ..." questions, and only when it points at the code (it,
that, the solution, O(n), recursively, duplicates, sorted, a language, faster, memory, error handling). "Can you explain
it?" and "What is the time complexity?" stay spoken. Live: all three give the optimized code first, in Python, then 3 or
4 spoken sentences. 13 tests. Mac: same.

## 2026-11-30 (round 50): career goal answers talk about the work, not the stack

Live model, 9 answers to "Where do you see yourself in five years?", "What are your career goals?", "What are your long
term goals?": most named 3 or 4 tools ("Java, Spring Boot, Kafka and Redis"), 5 said "high-throughput", 2 said "our
services" about the current employer, which sounds like staying put. They now get their own format (in the General
branch): one paragraph, 50 to 80 words, the work and responsibility the candidate wants to grow into and how this role
fits, at most one tool and only if it is the point, no buzzwords, never "our" / "we" about the current employer. Also
"What are your short-term and long-term goals?" was Technical: the personal question rule now allows hyphenated words.
Live, 3 runs: 61 to 74 words, 0 to 2 tools (was 3 to 4), no buzzwords, no current employer "our". 6 tests. Mac: same.

## 2026-11-30 (round 51): checks only, nothing to port

Visible text scanned again for dashes and middle dots after tonight's changes: the same 7 strings as round 26, all logs
or prompt text. Speed of judging one heard update (DetectType plus AutoTurnRules.IsLikelyCompleteQuestion) after the
Hinglish, follow-up and coding rules added tonight: 0.66 ms on the dev laptop, against 240 ms between updates; a test
now guards it under 5 ms. Mac: nothing to change.

## 2026-11-30 (round 52): why they are leaving: go further in their own field, never "new domains"

Live model, 9 answers to "Why are you leaving your current job?" / "Why are you looking for a change?" / "Why do you
want to switch jobs after five years?": 7 said they want to move "beyond payments and orders" into "new domains" (a
reason nobody gave, and a harmful one for a payments engineer interviewing at a payments company), 2 said "I've mastered
payments". New PromptBuilder.LeavingQuestion routes these to General before the why-this-company rule ("...leave your
current company?" was WhyRole) and the definition rule ("What is your reason for leaving?" was Technical), and the
General format for them: 1-2 sentences, 30 to 60 words, a positive forward-looking reason this role offers (a reason in
the facts if there is one), never criticise the employer, never "mastered", never leave your own field or move to new
domains, no tools. Live, 3 runs: domain change 0 of 9, mastered 0 of 9 (8 of 9 open with "more ownership"). Sweeps
unchanged. 5 tests. Mac: same.

## 2026-11-30 (round 53): how others describe you: no "he" for the manager, no feedback nobody gave

Live model: "How would your manager describe you?" called the manager "he" in 5 of 6 answers (nothing says who they
are), and listed tools; "What feedback have you received from your manager?" quoted feedback as given ("My manager said
my code is clean and easy to read"). General format branches now: how would your manager / colleagues / team describe
you, what would your boss say about you = 40 to 70 words, two or three qualities with a plain reason each from the kind
of work in the facts, no tool names, never quote anyone, "my manager" / "my team" / "they", never "he" or "she"; what
feedback have you received, what did your manager say = start with "The feedback I've had is [the feedback you
received]", then one line on how you use feedback. Live, 2 runs: gendered pronouns 0 of 8, the feedback gap kept both
times, no tools. 4 tests. Mac: same.

## 2026-11-30 (round 54): "Can you join in 30 days?" never gets a flat no; "start by telling me" is the request

Live model with a 60 day notice: "Can you join in 30 days?", "Can you join within two weeks?", "Could you start next
week?", "Can you start in 15 days?" were YesNo / General and came back as flat refusals ("No, my notice period is 60
days. That's the earliest I could start."), never offering to check a shorter notice. PromptBuilder.DetectType: can /
could / will / would you (be able to) join / start + a time (in, within, by, next, immediately, sooner ...) is now
Availability, before the yes or no rule; "start by / start with" is not a start date. AvailabilityReminder adds: asked
to start sooner than the notice allows, never refuse flatly: give it, then say you can check with your current
employer whether it can be shortened. Also "Can you start by telling me about yourself?" was YesNo: "can you start by
/ begin with <verb>ing ..." is now judged as the request that follows (Intro here). Live, 2 runs: 8 of 8 give the
notice and offer to check, none flat. Sweeps unchanged. 9 tests. Mac: same.

## 2026-11-30: developer-only switch REPLYSIS_TEST_STEALTH=1 (nothing to port)

Developer builds only: REPLYSIS_TEST_STEALTH=1 turns stealth on for one run without touching the saved setting, used to
check the Windows 10 window mode with hiding on. Result on the dev laptop (Windows 11 forced into the Windows 10 mode):
the main window is not layered, has display affinity 0x11 (excluded from capture), the self-test says Hidden, and a full
screen capture shows only what is behind it. Not yet run on a real Windows 10 machine. Mac: nothing to change.

## 2026-11-30: developer-only REPLYSIS_TEST_FAKE_SIGNIN=1 (nothing to port)

Developer builds only: with a loopback REPLYSIS_BACKEND_URL, REPLYSIS_TEST_FAKE_SIGNIN=1 opens the workspace under a
pretend account (never saved, nothing sent to the real server), so the main window can be checked on a machine with no
sign-in: the Windows 10 test VM. Mac: nothing to change.
