"""Exercise the built Windows exporter. Pass --espanso to also load the YAML in Espanso."""

import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile


ROOT = Path(__file__).resolve().parents[1]


def phrase(label, text, autotexts=(), review=(), folder=("Library", "SQL")):
    return dict(label=label, text=text, folder=list(folder), autotexts=list(autotexts),
                otherTriggers=[], review=list(review))


def run(args, *, ok=True, env=None):
    result = subprocess.run([str(x) for x in args], capture_output=True, timeout=45, env=env)
    if (result.returncode == 0) != ok:
        raise AssertionError((result.returncode, result.stdout, result.stderr))
    return result.stdout


def load_in_espanso(exe, output, area, yaml_file=None):
    config = area / "settings"
    runtime = area / "runtime"
    packages = area / "packages"
    for directory in [config / "config", config / "match", runtime, packages]:
        directory.mkdir(parents=True, exist_ok=True)
    (config / "config" / "default.yml").write_text("{}\n", encoding="utf-8")
    (config / "match" / "base.yml").write_text("matches: []\n", encoding="utf-8")
    if yaml_file:
        shutil.copyfile(yaml_file, config / "match" / yaml_file.name)
    else:
        shutil.copytree(output / "match", config / "match", dirs_exist_ok=True)
    env = dict(os.environ, ESPANSO_CONFIG_DIR=str(config), ESPANSO_RUNTIME_DIR=str(runtime),
               ESPANSO_PACKAGE_DIR=str(packages))
    return json.loads(run([exe, "match", "list", "--json"], env=env))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--exporter", type=Path, default=ROOT / "build" / "PhraseExpressExporter.exe")
    parser.add_argument("--espanso", type=Path, help="Path to Espanso 2 espansod.exe")
    args = parser.parse_args()
    multiline = "  SELECT 'Olá 👋';\r\n\t-- tab, colon: #, and backslash \\"
    first_form = "{#forminput -type 0 -text Name -def Guest -variablename Editor caption}"
    second_form = "{#forminput -type 1 -text Message}"
    choice = "{#forminput -type 4 -text Team -items East|West -vals East|West -def West}"
    rows = [
        phrase("Query", multiline, (":query", ":q", ":q")),
        phrase("One newline", "a\n"),
        phrase("Three newlines", "  a\n\n\n"),
        phrase("Prompt", "Dear " + first_form + ",\n" + second_form, (":prompt",), folder=("Forms",)),
        phrase("Choice", choice),
        phrase("Old prompt", "{#input -single -head Name}{#asc 013 -variablename Line break}{#asc 10}{#input -head Message -variablename Entry}"),
        phrase("Cursor", "left{#cursor}right"),
        phrase("Empty", "\r\n"),
        phrase("Macro", "before{#unknown -value abc}after"),
        phrase("Required", "{#forminput -type 0 -text Name -required}"),
        phrase("Different values", "{#forminput -type 4 -text Item -items a|b -vals 1|2}"),
        phrase("Nested", "{#forminput -type 0 -text Name -def {#other}}"),
        phrase("Literal", "keep {{literal}} in the source"),
        phrase("Rich", "caption", review=("Contains an image.",)),
        phrase("File shortcut", r"{#open C:\Docs\report.sql}", (":report",)),
        phrase("Quoted network file", r'{#open "\\server\team\notes.txt"}'),
        phrase("Parameterized file", r"{#open C:\Docs\report.sql -params parameter}"),
        phrase("Timestamp", "{#datetime -f yyyy-mm-dd hh:nn -locale pt-PT -variablename Timestamp} " + first_form),
        phrase("Shifted date", "{#datetime -f yyyy-mm-dd -shift 3}"),
        phrase("Linked sample", "See details now.", review=("Rich content contains a picture, object, table or link. See the saved RTF.",)),
    ]
    rows[-1]["richTextFile"] = "assets/000020.rtf"
    expected = {
        "Query": multiline.replace("\r\n", "\n"), "One newline": "a\n", "Three newlines": "  a\n\n\n",
        "Prompt": "Dear {{pe_form.field_1}},\n{{pe_form.field_2}}",
        "Choice": "{{pe_form.field_1}}", "Old prompt": "{{pe_form.field_1}}\n{{pe_form.field_2}}", "Cursor": "left$|$right",
        "Timestamp": "{{pe_date_1}} {{pe_form.field_1}}",
        "Linked sample": '<pre style="white-space: pre-wrap; font-family: inherit"><span>See <a href="https://example.invalid/reference?a=1&amp;b=2">details</a> now.</span></pre>',
    }
    with tempfile.TemporaryDirectory(prefix="phraseexpress-converter-test-") as temporary:
        area = Path(temporary)
        source = area / "library.json"
        (area / "assets").mkdir()
        rtf = r'{\rtf1\ansi\deff0{\fonttbl{\f0 Arial;}}\pard See {\field{\*\fldinst HYPERLINK "https://example.invalid/reference?a=1&b=2"}{\fldrslt details}} now.\par}'
        (area / rows[-1]["richTextFile"]).write_bytes(rtf.encode("ascii"))
        archive = dict(format="phraseexpress-editor-export/1", root="Library", source="Fixture",
                       skipped=["Trash (system folder)"], phrases=rows)
        original = json.dumps(archive, ensure_ascii=False)
        source.write_text(original, encoding="utf-8")
        for autotext in (False, True):
            dest = area / ("typed" if autotext else "search")
            command = [args.exporter, "convert", source, "--out", dest]
            output = run(command + (["--autotext"] if autotext else []))
            assert b"Espanso matches 9" in output and b"for review 11" in output
            assert b"Optional file-path matches: 2" in output
            yaml = (dest / "match" / "phraseexpress.yml").read_text(encoding="utf-8")
            report = (dest / "review.txt").read_text(encoding="utf-8")
            for entry in rows:
                if entry["label"] in expected:
                    assert f'label: "{entry["label"]}"' in yaml
                else:
                    assert entry["label"] in report and f'label: "{entry["label"]}"' not in yaml
            assert "Trash (system folder)" in report
            assert "multiline: true" in yaml and 'default: "Guest"' in yaml
            assert "type: choice" in yaml and 'default: "West"' in yaml
            assert 'format: "%Y-%m-%d %H:%M"' in yaml
            assert ("    triggers:" in yaml) == autotext
            if args.espanso:
                matches = load_in_espanso(args.espanso, dest, area)
                assert {m["label"]: m["replace"] for m in matches} == expected, matches
                shortcuts = {m["label"]: m["triggers"] for m in matches}
                assert shortcuts["Query"] == ([":query", ":q"] if autotext else ["(none)"])
                assert shortcuts["Prompt"] == ([":prompt"] if autotext else ["(none)"])
                verifier = [sys.executable, ROOT / "tests" / "verify_export.py", dest, "--archive", source,
                            "--espanso", args.espanso]
                run(verifier + (["--autotext"] if autotext else []))
            before = (dest / "match" / "phraseexpress.yml").read_bytes()
            run(command, ok=False)
            assert (dest / "match" / "phraseexpress.yml").read_bytes() == before
        assert source.read_text(encoding="utf-8") == original
        original_folders = ["A/B", "A:B", "Group", "group", "..", "NUL", "phrases.yml", "_hidden"]
        layout_archive = area / "topics.json"
        topic_rows = [phrase("Same description", "Body " + str(i), folder=["Root", item])
                      for i, item in enumerate(original_folders)]
        topic_rows += [phrase("For review", "{#unknown}", folder=["Root", "A/B"])]
        layout_archive.write_text(json.dumps(dict(archive, phrases=topic_rows)), encoding="utf-8")
        tree = area / "topics"
        run([args.exporter, "convert", layout_archive, "--out", tree, "--folders"])
        assert len(list((tree / "match" / "PhraseExpress" / "Root").glob("*/phrases.yml"))) == len(original_folders)
        reference = next(tree.rglob("reference.json"))
        assert json.loads(reference.read_text(encoding="utf-8"))[0]["folder"] == ["Root", "A/B"]
        if args.espanso:
            run([sys.executable, ROOT / "tests" / "verify_export.py", tree, "--archive", layout_archive,
                 "--espanso", args.espanso])
        duplicate_source = area / "duplicates.json"
        duplicate_rows = [
            phrase("Original", "Same\r\nbody", (":shared", ":shared", ":single")),
            phrase("Copy", "Same\nbody", folder=("Other",)),
            phrase("Original", "Different body", (":shared",)),
        ]
        duplicate_source.write_text(json.dumps(dict(archive, phrases=duplicate_rows)), encoding="utf-8")
        config = area / "direct-config"
        match = config / "match"
        match.mkdir(parents=True)
        unrelated = match / "base.yml"
        unrelated.write_bytes(b"matches: []\n")
        env = dict(os.environ, ESPANSO_CONFIG_DIR=str(config))
        direct = area / "direct-archive"
        command = [args.exporter, "convert", duplicate_source]
        output = run(command + ["--out", direct, "--espanso", "--folders"], env=env)
        assert b"1 repeated body text group(s), 1 shared abbreviation(s)" in output
        report = (direct / "review.txt").read_text(encoding="utf-8")
        bodies, abbreviations = report.split("Abbreviations used by multiple source entries:")
        assert "#1 Library / SQL / Original" in bodies and "#2 Other / Copy" in bodies and "#3" not in bodies
        assert '":shared":' in abbreviations and ":single" not in abbreviations
        assert "#1 Library / SQL / Original" in abbreviations and "#3 Library / SQL / Original" in abbreviations
        installed = match / "PhraseExpress"
        saved = {p.relative_to(installed): p.read_bytes() for p in installed.rglob("*.yml")}
        expected_files = direct / "match" / "PhraseExpress"
        assert saved == {p.relative_to(expected_files): p.read_bytes() for p in expected_files.rglob("*.yml")}
        assert sum(contents.count(b"  - label:") for contents in saved.values()) == 3
        assert not list(installed.rglob("*.json")) and unrelated.read_bytes() == b"matches: []\n"
        blocked = area / "blocked"
        run(command + ["--out", blocked, "--espanso"], ok=False, env=env)
        assert not blocked.exists() and not list(config.glob(".phraseexpress-publish-*"))
        assert saved == {p.relative_to(installed): p.read_bytes() for p in installed.rglob("*.yml")}

        portable_match = area / "portable config" / "match"
        portable_match.mkdir(parents=True)
        flat = area / "flat-archive"
        legacy = portable_match / "phraseexpress.yml"
        legacy.write_bytes(b"matches: []\n")
        run(command + ["--out", flat, "--espanso-match", portable_match], ok=False)
        assert not flat.exists() and legacy.read_bytes() == b"matches: []\n"
        legacy.unlink()
        run(command + ["--out", flat, "--espanso-match", str(portable_match) + os.sep])
        assert (portable_match / "PhraseExpress" / "phraseexpress.yml").read_bytes() == (
            flat / "match" / "phraseexpress.yml").read_bytes()

        dedup_source = area / "dedup.json"
        dedup_rows = duplicate_rows + [
            phrase("Repeat", "Same\nbody", (":single", ":shared"), folder=("Other",)),
            dict(phrase("Another hotkey", "Same\nbody", (":shared", ":single")), otherTriggers=["Ctrl+Shift+1"]),
            phrase("Open original", r"{#open C:\Docs\notes.txt}"),
            phrase("Open copy", r"{#open C:\Docs\notes.txt}"),
            rows[-1],
            phrase("Plain version", rows[-1]["text"]),
        ]
        dedup_original = json.dumps(dict(archive, phrases=dedup_rows))
        dedup_source.write_text(dedup_original, encoding="utf-8")
        dedup_dest = area / "dedup"
        dedup_match = area / "dedup-config" / "match"
        dedup_match.mkdir(parents=True)
        output = run([args.exporter, "convert", dedup_source, "--out", dedup_dest, "--skip-duplicates",
                      "--folders", "--autotext", "--espanso-match", dedup_match])
        assert b"Espanso matches 6" in output and b"Duplicate YAML entries skipped: 2" in output
        report = (dedup_dest / "review.txt").read_text(encoding="utf-8")
        assert "Skipped #4 (kept #1)" in report and "Skipped #7 (kept #6)" in report
        yaml = "\n".join(p.read_text(encoding="utf-8") for p in dedup_match.rglob("*.yml"))
        assert yaml.count('label: "Original"') == 2
        for label in ("Copy", "Another hotkey", "Linked sample", "Plain version"):
            assert f'label: "{label}"' in yaml
        assert 'label: "Repeat"' not in yaml and "    html:" in yaml
        paths = (dedup_dest / "optional" / "phraseexpress-file-paths.yml").read_text(encoding="utf-8")
        assert "Open original" in paths and "Open copy" not in paths
        assert dedup_source.read_text(encoding="utf-8") == dedup_original

        # Fail part way through conversion. The user must never see a completed-looking partial export.
        bad = area / "broken.json"
        archive["phrases"] = [rows[0], dict(label="Incomplete")]
        bad.write_text(json.dumps(archive), encoding="utf-8")
        run([args.exporter, "convert", bad, "--out", area / "failed"], ok=False)
        assert not (area / "failed").exists() and not list(area.glob(".phraseexpress-partial-*"))
        archive["phrases"] = []
        bad.write_text(json.dumps(archive), encoding="utf-8")
        run([args.exporter, "convert", bad, "--out", area / "empty"])
        if args.espanso:
            assert load_in_espanso(args.espanso, area / "empty", area) == []
        archive["captureComplete"] = False
        bad.write_text(json.dumps(archive), encoding="utf-8")
        run([args.exporter, "convert", bad, "--out", area / "interrupted"], ok=False)
        assert not (area / "interrupted").exists()
    engine = " and loaded by Espanso" if args.espanso else ""
    print(f"Passed. Twenty fixture phrases checked in both modes{engine}. Duplicate reporting and filtering, destination selection by flag, and empty and failed exports checked.")


if __name__ == "__main__":
    main()
