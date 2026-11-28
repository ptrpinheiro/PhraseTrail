"""Compare a finished export with the matches Espanso actually loads. Prints counts only."""

import argparse
from collections import Counter
from html.parser import HTMLParser
import json
from pathlib import Path, PureWindowsPath
import re
import shutil
import tempfile

from test_conversion import load_in_espanso


class LinkedHtml(HTMLParser):
    def __init__(self):
        super().__init__()
        self.text = []
        self.hrefs = []

    def handle_data(self, data):
        self.text.append(data)

    def handle_starttag(self, tag, attrs):
        if tag == "a":
            self.hrefs.append(dict(attrs)["href"])


def match_keys(matches, expected):
    result = Counter()
    for m in matches:
        text = m["replace"]
        triggers = tuple(m["triggers"])
        key = (m["label"], text, triggers, ())
        if key not in expected and text.startswith('<pre style="white-space: pre-wrap; font-family: inherit"><span>'):
            reader = LinkedHtml()
            reader.feed(text)
            reader.close()
            key = (m["label"], "".join(reader.text), triggers, tuple(reader.hrefs))
        result[key] += 1
    return result


def expected_text(raw):
    field = 0
    date = 0

    def replace_macro(match):
        nonlocal field, date
        name = match.group(1).lower()
        if name == "cursor":
            return "$|$"
        if name == "datetime":
            date += 1
            return "{{pe_date_" + str(date) + "}}"
        if name == "asc":
            code = int(re.search(r"#asc\s+(\d+)", match[0], re.I)[1])
            if code not in (10, 13):
                raise ValueError("Unexpected ASCII macro in active matches.")
            return chr(code)
        if name not in {"input", "forminput"}:
            raise ValueError("An active match contains an untranslated macro.")
        field += 1
        return "{{pe_form.field_" + str(field) + "}}"

    expanded = re.sub(r"\{#([\w-]+)[^{}]*\}", replace_macro, raw)
    return expanded.replace("\r\n", "\n").replace("\r", "\n")


def stored_path(raw):
    m = re.fullmatch(r"\s*\{#open[ \t]+([^{}\r\n]+)\}\s*", raw, flags=re.I)
    if m is None:
        return None
    value = m[1].strip()
    if value.startswith('"') and value.endswith('"'):
        value = value[1:-1]
    if (not PureWindowsPath(value).is_absolute() or any(c in value for c in '"<>|*?')
            or any(ord(c) < 32 for c in value) or ":" in value[2:]
            or re.search(r"\s+-[a-z]+(?:\s|$)", value, flags=re.I)):
        return None
    return value


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path, help="Export directory containing match and review.txt")
    parser.add_argument("--archive", type=Path, help="Source library.json for an offline conversion")
    parser.add_argument("--espanso", type=Path, required=True, help="Espanso 2 espansod.exe")
    parser.add_argument("--autotext", action="store_true", help="Expect the recorded abbreviations to be enabled")
    args = parser.parse_args()
    archive = (args.archive or args.directory / "library.json").resolve()
    library = json.loads(archive.read_text(encoding="utf-8"))
    if library.get("captureComplete") is False:
        raise ValueError("This is an interrupted capture.")
    rows = library["phrases"]
    report = (args.directory / "review.txt").read_text(encoding="utf-8")
    review = {int(n) for n in re.findall(r"^#(\d+) ", report, flags=re.MULTILINE)}
    duplicates = [(int(n), int(k)) for n, k in re.findall(r"^  Skipped #(\d+) \(kept #(\d+)\)$", report, re.MULTILINE)]
    skipped_duplicates = {n for n, _ in duplicates}
    if any(not 1 <= k < n <= len(rows) or k in skipped_duplicates for n, k in duplicates):
        raise ValueError("Invalid duplicate entry in the review report.")
    if not review.issubset(range(1, len(rows) + 1)):
        raise ValueError("Invalid entry number in the review report.")
    hierarchy = args.directory / "match" / "PhraseExpress"
    if hierarchy.is_dir():
        def reference_key(row):
            return json.dumps({k: v for k, v in row.items() if v is not None}, sort_keys=True)
        saved = Counter(reference_key(row) for file in hierarchy.rglob("reference.json")
                        for row in json.loads(file.read_text(encoding="utf-8")))
        if saved != Counter(reference_key(rows[n - 1]) for n in review):
            raise ValueError("The folder references differ from the original archive.")

    expected = Counter()
    paths = Counter()
    rich_files = forms = shortcut_count = readable = linked = 0
    for number, row in enumerate(rows, start=1):
        asset = row.get("richTextFile")
        if asset:
            path = (archive.parent / asset).resolve()
            if path.parent != archive.parent / "assets":
                raise ValueError(f"Unexpected RTF path for entry {number}.")
            with path.open("rb") as stream:
                if stream.read(5) != b"{\\rtf":
                    raise ValueError(f"Invalid RTF signature for entry {number}.")
            rich_files += 1
        if row["text"]:
            readable += 1
        if number in skipped_duplicates:
            continue
        label = row["label"] if (row["label"] or "").strip() else "Phrase " + str(number)
        path_text = stored_path(row["text"])
        if path_text:
            paths[("File path - " + label, path_text, ("(none)",), ())] += 1
        if number in review:
            continue
        text = expected_text(row["text"])
        if "{{pe_form." in text:
            forms += 1
        shortcuts = tuple(dict.fromkeys(s for s in row["autotexts"] if s and s.strip())) if args.autotext else ()
        shortcut_count += len(shortcuts)
        hrefs = ()
        if asset and row.get("review"):
            rtf = path.read_bytes().decode("latin1")
            hrefs = tuple(a or b for a, b in re.findall(r'\\fldinst\s+HYPERLINK\s+(?:"([^"{}\\\r\n]+)"|([^\s{}"\\]+))\s*\}', rtf, re.I))
            if not hrefs or len(hrefs) != len(re.findall(r"\\field\b", rtf, re.I)):
                raise ValueError(f"Unaccounted RTF field on active entry {number}.")
            linked += 1
        expected[(label, text, shortcuts or ("(none)",), hrefs)] += 1
    with tempfile.TemporaryDirectory(prefix="phraseexpress-verify-") as temp:
        matches = load_in_espanso(args.espanso, args.directory, Path(temp))
        optional = args.directory / "optional" / "phraseexpress-file-paths.yml"
        loaded = load_in_espanso(args.espanso, args.directory, Path(temp) / "paths-only", optional) if optional.is_file() else []
        path_matches = match_keys(loaded, paths)
        if path_matches != paths:
            raise ValueError("The optional file-path matches differ from the archive.")
        if optional.is_file():
            shutil.copyfile(optional, Path(temp) / "settings" / "match" / optional.name)
            combined = load_in_espanso(args.espanso, args.directory, Path(temp))
            combined_matches = match_keys(combined, expected + paths)
            if combined_matches != expected + paths:
                raise ValueError("Loading both YAML files together differed from the archive.")
    actual = match_keys(matches, expected)
    if actual != expected:
        missing = sum((expected - actual).values())
        extra = sum((actual - expected).values())
        raise ValueError(f"Espanso differed from the archive. Missing {missing}, unexpected {extra}.")
    print(f"Verified {len(rows)} archive entries, {len(matches)} Espanso matches, {len(review)} for review, "
          f"{forms} converted forms, {shortcut_count} enabled abbreviations, {rich_files} RTF backups, "
          f"{readable} nonempty text bodies, {linked} rich matches with verified links, {len(loaded)} optional file-path matches.")


if __name__ == "__main__":
    main()
