"""Exercise the shipping provider request without a key or network connection."""
import ast
from pathlib import Path
from types import SimpleNamespace
import unittest
import urllib.parse

source = Path(__file__).resolve().parents[2] / "speechmatics_engine.py"
tree = ast.parse(source.read_text(encoding="utf-8"))
names = {"_deepgram_keyterms", "_deepgram_url", "_deepgram_flux"}
scope = {"os": __import__("os"), "urllib": urllib, "args": SimpleNamespace(utterance_silence=1.0), "SAMPLE_RATE": 16000,
         "DEEPGRAM_URL": "wss://api.deepgram.com/v1/listen", "DEEPGRAM_MAX_KEYTERMS": 150, "DEEPGRAM_KEYTERM_BYTES": 900, "DEEPGRAM_FLUX_KEYTERM_BYTES": 2400, "DEEPGRAM_FLUX_MAX_KEYTERMS": 100,
                  "_load_extra_vocab": lambda: [],
         # _deepgram_flux reads this module flag (added with the Flux fallback); without it the test died with a NameError.
         "_flux_given_up": False}
constants = {"DEEPGRAM_URL", "DEEPGRAM_MAX_KEYTERMS", "DEEPGRAM_KEYTERM_BYTES", "DEEPGRAM_FLUX_KEYTERM_BYTES", "DEEPGRAM_FLUX_MAX_KEYTERMS", "_DEEPGRAM_BUILTIN_TERMS", "SAMPLE_RATE"}
for node in tree.body:
    if isinstance(node, ast.Assign) and any(isinstance(t, ast.Name) and t.id in constants for t in node.targets):
        exec(compile(ast.Module(body=[node], type_ignores=[]), str(source), "exec"), scope)
exec(compile(ast.Module(body=[n for n in tree.body if isinstance(n, ast.FunctionDef) and n.name in names],
                        type_ignores=[]), str(source), "exec"), scope)


class StreamingOptions(unittest.TestCase):
    def test_entity_formatting_cannot_hold_up_live_words(self):
        query = urllib.parse.parse_qs(urllib.parse.urlsplit(scope["_deepgram_url"]()).query)
        self.assertEqual(query["no_delay"], ["true"])
        self.assertEqual(query["interim_results"], ["true"])
        self.assertEqual(query["endpointing"], ["200"])
        self.assertEqual(query["sample_rate"], ["16000"])

    def test_candidate_terms_precede_generic_dictionary_and_deduplicate(self):
        scope["_load_extra_vocab"] = lambda: [{"content": t} for t in ["AcmePlatform", "Python", "python"]]
        terms = scope["_deepgram_keyterms"]()
        self.assertEqual(terms[:2], ["AcmePlatform", "Python"])
        self.assertEqual(sum(t.lower() == "python" for t in terms), 1)

    def test_long_unicode_vocabulary_is_bounded(self):
        scope["_load_extra_vocab"] = lambda: [{"content": "Company" + str(i) + "界" * 30} for i in range(170)]
        terms = scope["_deepgram_keyterms"]()
        # Other scripts count double, so a list of them stays far under the provider's 500 tokens.
        # (this very list was accepted live on 2026-12-13).
        self.assertLessEqual(sum(sum(1 for b in t.encode("utf-8") if b >= 0x80) for t in terms), 450)
        self.assertLessEqual(sum(len(t.encode("utf-8")) + 1 for t in terms), 900)
        self.assertLessEqual(len(terms), 150)
        self.assertIn("Replysis", terms)

    def test_a_real_resume_cannot_crowd_out_the_shared_tech_words(self):
        # A real 120-word resume list used the whole old 480 byte budget: Git, GitHub, Spring Boot and Kafka were never
        # sent and the owner's "Git and GitHub" came out as "guitar and guitar" (2026-12-13).
        resume = ("DataStage InfoSphere Information Server DB2 Oracle Hive Teradata Netezza Snowflake Informatica Autosys "
                  "Unix Linux Shell Scripting Agile Scrum JIRA Confluence ServiceNow Bitbucket Tableau PowerBI Hadoop Spark "
                  "PySpark Sqoop HDFS Banking Warehouse Datamart Mainframe COBOL JCL Erwin Toad Putty WinSCP Citibank Wells "
                  "Fargo Chase Capital One Deloitte Accenture Cognizant Infosys Hyderabad Charlotte Dallas Texas Kanban "
                  "Waterfall Sequencer Transformer Lookup Aggregator Joiner Merge Funnel Pivot Surrogate Dimension Fact "
                  "Kimball Inmon OLAP OLTP Databricks Synapse ADF Glue Redshift Athena Lambda CloudWatch Airflow dbt").split()
        scope["_load_extra_vocab"] = lambda: [{"content": t} for t in resume]
        terms = scope["_deepgram_keyterms"]()
        for word in ["Git", "GitHub", "Spring Boot", "Kafka", "Java", "DataStage"]:
            self.assertIn(word, terms)
        # Flux refused the 900 byte list with HTTP 400 and the owner's app could not connect at all (2026-12-13).
        # Flux takes at most 100 terms (101 refused live, 2026-12-13), whatever their length.
        flux = scope["_deepgram_keyterms"](scope["DEEPGRAM_FLUX_KEYTERM_BYTES"], scope["DEEPGRAM_FLUX_MAX_KEYTERMS"])
        self.assertLessEqual(len(flux), 100)
        self.assertGreaterEqual(len(flux), 95)
        for word in ["Git", "GitHub", "Spring Boot", "Kafka", "Java"]:
            self.assertIn(word, flux)
        # Measured live on nova-3: 1200 bytes accepted, 1300 refused with HTTP 400.
        self.assertLessEqual(sum(len(t.encode("utf-8")) + 1 for t in terms), 900)


if __name__ == "__main__":
    unittest.main()
