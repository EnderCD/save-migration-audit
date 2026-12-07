import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parent
DOTNET = os.environ.get("DOTNET", "dotnet")


class Cli(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        tmp = tempfile.TemporaryDirectory()
        cls.addClassCleanup(tmp.cleanup)
        build = subprocess.run(
            [DOTNET, "build", str(ROOT / "SaveMigrationAudit.csproj"),
             "--nologo", "--artifacts-path", tmp.name],
            text=True, capture_output=True, timeout=90)
        if build.returncode != 0:
            raise RuntimeError(build.stdout + build.stderr)
        cls.dll = next(Path(tmp.name).glob("bin/*/debug/SaveMigrationAudit.dll"))

    def run_audit(self, current=6, supported=(1,), edges=(), strict=False, raw=None):
        if raw is None:
            raw = json.dumps(dict(current=current, supported=supported,
                                  edges=[{"from": a, "to": b} for a, b in edges]))
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "graph.json"
            path.write_text(raw, encoding="utf-8")
            return subprocess.run([DOTNET, str(self.dll), str(path)] + (["--strict-edges"] if strict else []),
                                  capture_output=True, text=True, timeout=10)

    def report(self, expected, **kwargs):
        result = self.run_audit(**kwargs)
        self.assertEqual(expected, result.returncode, result.stderr)
        data = json.loads(result.stdout)
        self.assertEqual(data["passed"], expected == 0)
        return data

    def test_demo_and_current(self):
        data = self.report(0, raw=(ROOT / "example.json").read_text(encoding="utf-8"), strict=True)
        self.assertEqual([row["witnesses"] for row in data["routes"]], [[[1, 2, 4, 6]], [[2, 4, 6]], [[6]]])

    def test_missing(self):
        data = self.report(1, edges=[(1, 2)])
        self.assertEqual(data["routes"], [{"start": 1, "status": "missing", "witnesses": []}])

    def test_two_witnesses_through_shared_prefix(self):
        edges = [(1, 2), (2, 6), (2, 3), (2, 4), (3, 6), (4, 6)]
        data = self.report(1, edges=edges)
        self.assertEqual(data["routes"][0]["witnesses"], [[1, 2, 3, 6], [1, 2, 4, 6]])
        self.assertEqual(data["routes"][0]["status"], "ambiguous")
        self.assertEqual(data, self.report(1, edges=list(reversed(edges))))

    def test_advisory_and_strict_edges(self):
        edges = [(1, 6), (1, 2), (2, 3), (4, 5), (5, 6)]
        data = self.report(0, edges=edges)
        self.assertEqual(data["deadEndEdges"], [{"from": 1, "to": 2}, {"from": 2, "to": 3}])
        self.assertEqual(data["unusedEdges"], [{"from": 4, "to": 5}, {"from": 5, "to": 6}])
        self.assertEqual(data["routes"], self.report(1, edges=edges, strict=True)["routes"])

    def test_saturates_dense_dag(self):
        data = self.report(1, current=51, edges=[(a, b) for a in range(1, 51) for b in range(a + 1, 52)])
        self.assertEqual(len(data["routes"][0]["witnesses"]), 2)

    def test_long_chain_is_iterative(self):
        data = self.report(0, current=3000, edges=[(a, a + 1) for a in range(1, 3000)])
        self.assertEqual(len(data["routes"][0]["witnesses"][0]), 3000)

    def test_invalid_graphs(self):
        for kwargs in ({"edges": [(1, 1)]}, {"edges": [(2, 1)]}, {"edges": [(1, 7)]},
                       {"edges": [(1, 6), (1, 6)]}, {"supported": (1, 1)}, {"supported": (7,)},
                       {"supported": ()}, {"current": -1}, {"current": True}):
            with self.subTest(kwargs=kwargs):
                result = self.run_audit(**kwargs)
                self.assertEqual(result.returncode, 2)
                self.assertEqual(result.stdout, "")
                self.assertTrue(result.stderr.startswith("error:"))

    def test_schema_and_bad_json(self):
        for raw in ('{"current":6,"current":6,"supported":[1],"edges":[]}',
                    '{"current":6,"supported":[1],"edges":[{"from":1,"to":6,"name":"x"}]}',
                    '{"current":6,"supported":[1],"edges":{}}', '{bad'):
            with self.subTest(raw=raw):
                self.assertEqual(self.run_audit(raw=raw).returncode, 2)

    def test_bom_and_size_limit(self):
        self.report(0, raw='\ufeff{"current":6,"supported":[6],"edges":[]}')
        self.assertEqual(self.run_audit(raw=" " * (2 * 1024 * 1024 + 1)).returncode, 2)


if __name__ == "__main__":
    unittest.main()
