"""Synthetic Companion64 export checks. No game telemetry."""
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
DATA = ROOT / "tests/fixtures/cas_synthetic"
TOOL = ROOT / "tools/compare_cas_ab.py"


class ComparisonTests(unittest.TestCase):
    def temporary(self, suffix):
        with tempfile.NamedTemporaryFile(suffix=suffix, delete=False) as f:
            path = Path(f.name)
        self.addCleanup(path.unlink, missing_ok=True)
        return path

    def compare(self, a, b, *args):
        return subprocess.check_output(
            [sys.executable, TOOL, DATA / a, DATA / b, *args], text=True
        )

    def test_mixed_exports_and_markdown(self):
        report = self.temporary(".md")
        out = self.compare("synthetic_A_hotspots.csv", "synthetic_B_summary.json", "--markdown", report)
        self.assertEqual(report.read_text(encoding="utf-8"), out)
        self.assertIn("25 GetVisibleCASParts / avgMs | 4 | 3 | -1 | -25.00%", out)
        self.assertIn("frameStats / p95Ms", out)
        self.assertIn("frameStats / onePercentLowMs", out)
        self.assertIn("- None.", out)

    def test_zero_calls_and_unequal_samples(self):
        out = self.compare("synthetic_A_summary.json", "synthetic_unequal_hotspots.csv")
        self.assertIn("probe 30 has zero calls", out)
        self.assertIn("Unequal sample: probe 26", out)
        self.assertIn("Regression: memoryStats / currentCommittedMb", out)
        self.assertIn("Regression: memoryStats / currentLargestFreeMb", out)
        self.assertIn("Regression: 25 GetVisibleCASParts / avgMs", out)

    def test_scoped_grid_costs(self):
        a = self.temporary(".csv")
        b = self.temporary(".csv")
        header = "probeId,callCount,totalMs,avgMs,maxMs\n"
        a.write_text(header + "28,2,20,10,10\n40,8,12,1.5,2\n54,1,1,1,1\n")
        b.write_text(header + "28,4,40,10,10\n40,12,12,1,1\n54,0,0,0,0\n")
        out = self.compare(a, b)
        self.assertIn("40 GetCASThumbnailImage | 6 | 3 | -3 | -50.00%", out)
        self.assertIn("54 ItemRowsChanged / callCount | 1 | 0", out)

    def test_missing_is_not_zero(self):
        path = self.temporary(".json")
        path.write_bytes((DATA / "synthetic_A_summary.json").read_bytes())
        out = self.compare(path, "synthetic_B_summary.json")
        self.assertIn("probe 30 missing", out)
        self.assertIn("30 Hair.HideUnusedIcons / callCount | N/A | 10 | N/A | N/A", out)


if __name__ == "__main__":
    unittest.main()
