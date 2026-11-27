"""Render the tracked Markdown as a static documentation site."""
import argparse
from html import escape
from html.parser import HTMLParser
from pathlib import Path, PurePosixPath
import posixpath
import shutil
import subprocess
import unicodedata
from urllib.parse import quote, unquote, urlsplit, urlunsplit

from markdown_it import MarkdownIt


REPO_URL = "https://github.com/WandersondeSouza/mpv.net"
SITE = urlsplit("https://wandersondesouza.github.io/mpv.net/")
STYLES = """
:root { color-scheme: light dark; font: 100%/1.6 system-ui, sans-serif; }
body { margin: 0; }
main { max-width: 65rem; margin: auto; padding: 1rem clamp(1rem,4vw,3rem) 4rem; }
nav { padding-bottom: .75rem; border-bottom: 1px solid GrayText; }
a { color: LinkText; overflow-wrap: anywhere; }
h1,h2,h3 { line-height: 1.25; }
pre, table { display: block; overflow-x: auto; }
pre, :not(pre) > code { background: color-mix(in srgb,Canvas 90%,CanvasText); border-radius: .3rem; }
pre { padding: .8rem; } :not(pre) > code { padding: .08em .22em; }
table { border-collapse: collapse; }
th, td { border: 1px solid GrayText; padding: .45rem .65rem; text-align: left; }
img { max-width: 100%; height: auto; }
"""


def published_path(path):
    if path == "README.md":
        return "index.html"
    parts = PurePosixPath(path).with_suffix(".html").parts
    return "/".join(part.lstrip(".") for part in parts)


def heading_slug(label):
    return "".join(
        "-" if char == " " else char
        for char in label.lower()
        if char in "-_ " or unicodedata.category(char)[0] in "LMN"
    )


class PageLinks(HTMLParser):
    def __init__(self, html):
        super().__init__()
        self.anchors = set()
        self.destinations = []
        self.feed(html)

    def handle_starttag(self, tag, attrs):
        attrs = dict(attrs)
        for key in ("id", "name") if tag == "a" else ("id",):
            if key in attrs:
                self.anchors.add(attrs[key])
        key = {"a": "href", "img": "src"}.get(tag)
        if key and attrs.get(key):
            self.destinations.append(attrs[key])


def build(root, output):
    tracked = set(subprocess.check_output(
        ["git", "ls-files", "-z"], cwd=root
    ).decode("utf-8").split("\0")) - {""}
    docs = {path: published_path(path) for path in tracked if path.endswith(".md")}
    paths = set(docs.values())
    if len(paths) != len(docs):
        raise ValueError("Published Markdown paths must be unique")
    folders = {str(parent) for path in tracked for parent in PurePosixPath(path).parents}
    parser = MarkdownIt("commonmark", {"html": True}).enable("table")
    assets = set()
    pages = {}

    def rewrite(url, source, image):
        parsed = urlsplit(url)
        source_dir = posixpath.dirname(source)
        page_dir = posixpath.dirname(docs[source])
        fragment = parsed.fragment
        if parsed.netloc.lower() == SITE.netloc and parsed.path.startswith(SITE.path):
            target = unquote(parsed.path[len(SITE.path):]) or "index.html"
        elif parsed.scheme or parsed.netloc or not parsed.path:
            return url
        else:
            target = posixpath.normpath(posixpath.join(source_dir, unquote(parsed.path)))
            target = docs.get(target, target)
            if target in tracked and image:
                assets.add(target)
            elif target not in paths:
                if target not in tracked and target not in folders:
                    raise ValueError(f"{source}: missing destination {url}")
                route = "tree" if target in folders else "blob"
                return urlunsplit((
                    "https", "github.com", f"/WandersondeSouza/mpv.net/{route}/master/{quote(target)}",
                    parsed.query, fragment,
                ))
        return urlunsplit(("", "", quote(posixpath.relpath(target, page_dir or ".")), parsed.query, fragment))

    for source, destination in sorted(docs.items()):
        source_file = root / source
        if source_file.is_symlink():
            raise ValueError(f"Markdown source is a symbolic link: {source}")
        tokens = parser.parse(source_file.read_text(encoding="utf-8-sig"))
        used_slugs = set()
        title = PurePosixPath(source).stem
        for index, token in enumerate(tokens):
            if token.type == "heading_open":
                label = "".join(
                    item.content for item in tokens[index + 1].children or []
                    if item.type in {"text", "code_inline", "image"}
                )
                if token.tag == "h1":
                    title = label
                slug = anchor = heading_slug(label)
                suffix = 1
                while anchor in used_slugs:
                    anchor = f"{slug}-{suffix}"
                    suffix += 1
                used_slugs.add(anchor)
                token.attrSet("id", anchor)
            for child in token.children or []:
                key = {"link_open": "href", "image": "src"}.get(child.type)
                if key and (url := child.attrGet(key)):
                    child.attrSet(key, rewrite(url, source, child.type == "image"))

        content = parser.renderer.render(tokens, parser.options, {})
        index_url = posixpath.relpath("index.html", posixpath.dirname(destination) or ".")
        pages[destination] = f"""<!doctype html>
<html lang="pt-BR">
<meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>{escape(title)}</title>
<style>{STYLES}</style>
<main>
<nav aria-label="Documentação"><a href="{index_url}">Índice da documentação</a> · <a href="{REPO_URL}">Repositório</a></nav>
<article>{content}</article>
</main>
</html>
"""

    navigation = {name: PageLinks(html) for name, html in pages.items()}
    verified = 0
    for name, page in navigation.items():
        for url in page.destinations:
            link = urlsplit(url)
            if link.scheme or link.netloc:
                continue
            target = posixpath.normpath(posixpath.join(posixpath.dirname(name), unquote(link.path))) if link.path else name
            if target not in pages and target not in assets:
                raise ValueError(f"{name}: missing site link {url}")
            if link.fragment and target in navigation and unquote(link.fragment) not in navigation[target].anchors:
                raise ValueError(f"{name}: missing site anchor {url}")
            verified += 1

    for name, html in pages.items():
        path = output / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(html, encoding="utf-8")
    for asset in sorted(assets):
        source = root / asset
        if source.is_symlink() or not source.resolve().is_relative_to(root):
            raise ValueError(f"Invalid documentation image: {asset}")
        path = output / asset
        path.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(source, path)
    print(f"{len(pages)} pages, {len(assets)} images and {verified} verified internal links.")


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("output", type=Path, help="New or empty output directory")
    args = cli.parse_args()
    if args.output.exists() and (not args.output.is_dir() or any(args.output.iterdir())):
        cli.error("output must be a new or empty directory")
    build(Path(__file__).resolve().parents[2], args.output.resolve())


if __name__ == "__main__":
    main()
