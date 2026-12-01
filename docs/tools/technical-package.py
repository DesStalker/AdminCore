"""Build the editable release description and its offline evidence bundle (python-docx + Pillow)."""
from io import BytesIO
from pathlib import Path
import re
import shutil
import subprocess
import argparse
from urllib.parse import quote, unquote, urlsplit
from xml.etree import ElementTree
from zipfile import ZIP_DEFLATED, ZipFile

from docx import Document
from docx.enum.style import WD_STYLE_TYPE
from docx.enum.table import WD_CELL_VERTICAL_ALIGNMENT
from docx.enum.text import WD_ALIGN_PARAGRAPH
from docx.oxml import OxmlElement
from docx.oxml.ns import qn
from docx.opc.constants import RELATIONSHIP_TYPE as RT
from docx.shared import Cm, Pt, RGBColor
from PIL import Image


ROOT = Path(__file__).resolve().parents[2]
SOURCE = ROOT / "docs/prototype-2.1.md"
OUT = ROOT / "artifacts/final/technical"
DOC = OUT / "AdminCore-2.1.0.docx"
LINK = re.compile(r"\[([^\]]+)\]\(([^)]+)\)")
TOKENS = re.compile(r"(\*\*[^*]+\*\*|`[^`]+`|\[[^\]]+\]\([^)]+\))")
FIGURE = ROOT / "docs/evidence/final/web/workspace-download.png"
TOAST = ROOT / "docs/evidence/rc4.1/native/unread-toast.png"


def markup(tag, **attributes):
    node = OxmlElement(tag)
    for name, value in attributes.items():
        node.set(qn("w:" + name), str(value))
    return node


def local_link(source, url):
    item = urlsplit(url)
    if item.scheme or not item.path:
        return None
    path = (source.parent / unquote(item.path)).resolve()
    if source != SOURCE and path.is_relative_to(ROOT / "artifacts"):
        return path
    if not path.is_relative_to(ROOT) or not path.exists():
        raise ValueError(f"Unresolved link from {source.relative_to(ROOT)} to {url}")
    return path


def materials_path(path):
    return Path("materials") / path.relative_to(ROOT)


def collect_sources():
    tracked = {ROOT / f.decode("utf-8") for f in subprocess.check_output(
        ["git", "-C", str(ROOT), "ls-files", "-z"]).split(b"\0") if f}
    final = ROOT / "docs/evidence/final"
    pending = {SOURCE, TOAST, FIGURE, *(p for p in final.rglob("*") if p.is_file())}
    selected = set()
    while pending:
        path = pending.pop()
        if path in selected:
            continue
        if path not in tracked and path != SOURCE and not path.is_relative_to(final):
            raise ValueError(f"Untracked source cannot be distributed: {path}")
        selected.add(path)
        if path.suffix.lower() != ".md":
            continue
        prose = re.sub(r"```.*?```", "", path.read_text(encoding="utf-8"), flags=re.S)
        for _, target in LINK.findall(prose):
            child = local_link(path, target)
            if child is None:
                continue
            if child.is_relative_to(ROOT / "artifacts"):
                continue  # Historical lab documentation also links to private, local-only runs.
            if child.is_dir():
                pending.update(p for p in tracked if p.is_relative_to(child))
            else:
                pending.add(child)
    return sorted(selected)


def hyperlink(paragraph, label, url):
    local = local_link(SOURCE, url)
    dest = quote(materials_path(local).as_posix()) if local else url
    rel = paragraph.part.relate_to(dest, RT.HYPERLINK, is_external=True)
    link = markup("w:hyperlink", history=1)
    link.set(qn("r:id"), rel)
    run = paragraph.add_run(label)
    run.font.color.rgb = RGBColor.from_string("793049")
    run.underline = True
    link.append(run._r)
    paragraph._p.append(link)


def rich(p, line):
    for value in TOKENS.split(line):
        if value.startswith("**"):
            p.add_run(value[2:-2]).bold = True
        elif value.startswith("`"):
            r = p.add_run(value[1:-1])
            r.font.name = "Consolas"
            r.font.size = Pt(9.5)
        elif match := LINK.fullmatch(value):
            hyperlink(p, *match.groups())
        else:
            p.add_run(value)


def table(doc, rows):
    grid = doc.add_table(rows=0, cols=len(rows[0]))
    grid.autofit = False
    widths = [4.35, 12.45] if len(rows[0]) == 2 else [16.8 / len(rows[0])] * len(rows[0])
    for col, width in zip(grid.columns, widths):
        col.width = Cm(width)
    settings = grid._tbl.tblPr
    borders = markup("w:tblBorders")
    for side in ("top", "left", "bottom", "right", "insideH", "insideV"):
        borders.append(markup("w:" + side, val="single", sz=4, color="D9D9D9"))
    settings.append(borders)
    margins = markup("w:tblCellMar")
    for side, size in (("top", 68), ("bottom", 68), ("left", 95), ("right", 95)):
        margins.append(markup("w:" + side, w=size, type="dxa"))
    settings.append(margins)
    for i, values in enumerate(rows):
        row = grid.add_row()
        row._tr.get_or_add_trPr().append(markup("w:cantSplit"))
        if not i:
            row._tr.get_or_add_trPr().append(markup("w:tblHeader", val="true"))
        for j, (cell, text) in enumerate(zip(row.cells, values)):
            cell.width = Cm(widths[j])
            cell.vertical_alignment = WD_CELL_VERTICAL_ALIGNMENT.CENTER
            cell._tc.get_or_add_tcPr().append(markup("w:shd", fill="37363B" if not i else ("F5F5F5" if i % 2 == 0 else "FFFFFF")))
            p = cell.paragraphs[0]
            p.style = "Table text"
            rich(p, text)
            for run in p.runs:
                if not i:
                    run.bold = True
                    run.font.color.rgb = RGBColor(255, 255, 255)
                elif j == 0:
                    run.bold = True


def screenshot(doc, path, crop, width, caption):
    with Image.open(path) as original:
        visible = original.crop(crop)
        stream = BytesIO()
        visible.save(stream, "PNG")
        stream.seek(0)
    p = doc.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    p.paragraph_format.keep_with_next = True
    p.paragraph_format.space_after = Pt(3)
    picture = p.add_run().add_picture(stream, width=Cm(width))
    picture._inline.docPr.set("descr", caption)
    p = doc.add_paragraph(style="Evidence")
    p.add_run(caption + "  ")
    hyperlink(p, "Повний знімок", path.relative_to(SOURCE.parent).as_posix())


def build(document_only):
    doc = Document()
    section = doc.sections[0]
    section.page_width, section.page_height = Cm(21), Cm(29.7)
    section.left_margin = section.right_margin = Cm(2.1)
    section.top_margin, section.bottom_margin = Cm(1.9), Cm(1.8)
    section.header_distance, section.footer_distance = Cm(.8), Cm(.8)
    normal = doc.styles["Normal"]
    normal.font.name, normal.font.size, normal.font.color.rgb = "Calibri", Pt(11), RGBColor.from_string("24252B")
    normal.paragraph_format.space_after = Pt(6)
    normal.paragraph_format.line_spacing = 1.12
    normal.element.get_or_add_rPr().append(markup("w:lang", val="uk-UA"))
    for name, size in [("Title", 27), ("Heading 1", 18), ("Heading 2", 14)]:
        style = doc.styles[name]
        style.font.name, style.font.size, style.font.bold = "Calibri", Pt(size), True
        style.font.color.rgb = RGBColor(0, 0, 0)
        rpr = style.element.get_or_add_rPr()
        rfonts = rpr.find(qn("w:rFonts"))
        if rfonts is not None:
            for attr in ("asciiTheme", "hAnsiTheme", "cstheme"):
                rfonts.attrib.pop(qn("w:" + attr), None)
        props = style.element.get_or_add_pPr()
        for border in props.findall(qn("w:pBdr")):
            props.remove(border)
        style.paragraph_format.space_before = Pt(12)
        style.paragraph_format.space_after = Pt(5)
    for name, size, color in (("Evidence", 9, "515156"), ("Table text", 10.5, "24252B")):
        style = doc.styles.add_style(name, WD_STYLE_TYPE.PARAGRAPH)
        style.base_style = normal
        style.font.size, style.font.color.rgb = Pt(size), RGBColor.from_string(color)
        style.paragraph_format.space_before = Pt(4 if name == "Evidence" else 0)
        style.paragraph_format.space_after = Pt(5 if name == "Evidence" else 0)
    header = section.header.paragraphs[0]
    header.style = "Evidence"
    line = header.add_run("AdminCore  /  Технічна документація")
    line.bold = True
    line.font.color.rgb = RGBColor(0, 0, 0)
    footer = section.footer.paragraphs[0]
    footer.style = "Evidence"
    footer.alignment = WD_ALIGN_PARAGRAPH.RIGHT
    footer.add_run("Версія 2.1.0   ·   ")
    page_field = markup("w:fldSimple", instr="PAGE")
    page_field.append(footer.add_run("1")._r)
    footer._p.append(page_field)
    doc.core_properties.title = "Технічний опис прототипу AdminCore"
    doc.core_properties.author = "AdminCore"
    doc.core_properties.subject = "Архітектура, встановлення та результати перевірок прототипу"

    lines = iter(SOURCE.read_text(encoding="utf-8").splitlines())
    section_name = ""
    after_table = False
    for line in lines:
        if not line.strip():
            continue
        if line.startswith("# "):
            doc.add_paragraph(line[2:], style="Title")
        elif line.startswith("## "):
            section_name = line[3:]
            h = doc.add_heading(section_name, level=1)
            if section_name not in ("Архітектура платформи", "Взаємодія модулів"):
                h.paragraph_format.page_break_before = True
        elif line.startswith("|"):
            rows = []
            while line.startswith("|"):
                if not re.match(r"^\|[- :|]+$", line):
                    rows.append([part.strip() for part in line.strip("|").split("|")])
                line = next(lines, "")
            table(doc, rows)
            after_table = True
        else:
            is_source = line.startswith("**Джерела")
            p = doc.add_paragraph(style="Evidence" if is_source else "Normal")
            if after_table:
                p.paragraph_format.space_before = Pt(7)
                after_table = False
            rich(p, line)
            if is_source and section_name == "Архітектура платформи":
                p = doc.add_paragraph()
                p.paragraph_format.space_before = Pt(12)
                p.add_run("Як користуватися пакетом. ").bold = True
                p.add_run("Розпакуйте ZIP у спільну папку. Посилання у тексті відкривають локальні контракти, журнали та повнорозмірні знімки. ")
                hyperlink(p, "Текст у форматі Markdown", SOURCE.name)
                p.add_run(" можна використовувати окремо від документа Word.")
            if is_source and section_name == "Постачання сервера та клієнтів":
                screenshot(doc, FIGURE, (232, 76, 1070, 560), 15.9,
                           "Рисунок 1. Робочий простір Web та видача інсталятора з контейнерного сервера.")
            if is_source and section_name == "Експерименти та межі висновків":
                screenshot(doc, TOAST, (678, 168, 1011, 316), 9.0,
                           "Рисунок 2. Сповіщення реальної події в центрі Windows на ізольованому стенді.")
    OUT.mkdir(parents=True, exist_ok=True)
    doc.save(DOC)
    if document_only:
        return
    paths = collect_sources()
    archive = OUT.parent / "AdminCore-Technical-2.1.0.zip"
    with ZipFile(archive, "w", compression=ZIP_DEFLATED) as pack:
        pack.write(DOC, DOC.name)
        for path in paths:
            target = materials_path(path)
            target_path = OUT / target
            target_path.parent.mkdir(parents=True, exist_ok=True)
            if path.suffix == ".md" and path != SOURCE:
                def keep_public(match):
                    if "artifacts/" not in match[2]:
                        return match[0]
                    destination = local_link(path, match[2])
                    return (match[1] + " (локальний файл стенда)"
                            if destination and destination.is_relative_to(ROOT / "artifacts") else match[0])
                target_path.write_text(LINK.sub(keep_public, path.read_text(encoding="utf-8")), encoding="utf-8")
            else:
                shutil.copyfile(path, target_path)
            pack.write(target_path, target.as_posix())
    with ZipFile(archive) as pack, ZipFile(DOC) as word:
        if pack.testzip() or word.testzip():
            raise ValueError("Damaged technical package.")
        linked = ElementTree.fromstring(word.read("word/_rels/document.xml.rels"))
        for item in linked:
            url = item.get("Target", "")
            if item.get("Type") == RT.HYPERLINK and not urlsplit(url).scheme:
                pack.getinfo(unquote(url))
    print(f"{DOC.name} and {len(paths)} offline source files.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--document-only", action="store_true")
    build(parser.parse_args().document_only)
