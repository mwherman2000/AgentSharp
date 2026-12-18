#!/usr/bin/env python3
"""
Builds "Antigua and Barbuda Special Economic Zone (ABSEZ) -- Comprehensive
Outside-In GTM Perspective" per the Consort report spec.
TARGET: Antigua and Barbuda Special Economic Zone (ABSEZ)
Engagement context: evaluating ABSEZ as a potential technology partnership.
"""

import os
from docx import Document
from docx.shared import Pt, Inches, RGBColor, Emu
from docx.enum.text import WD_ALIGN_PARAGRAPH
from docx.enum.table import WD_TABLE_ALIGNMENT, WD_ALIGN_VERTICAL
from docx.oxml.ns import qn
from docx.oxml import OxmlElement
from docx.enum.section import WD_SECTION

# ---------------------------------------------------------------------------
# COLORS
# ---------------------------------------------------------------------------
NAVY_TEXT   = RGBColor(0x10, 0x2A, 0x43)
NAVY_FILL   = RGBColor(0x07, 0x1F, 0x4D)
GOLD        = RGBColor(0xD8, 0xA5, 0x42)
BLUE_MID    = RGBColor(0x3C, 0x78, 0xA8)
BLUE_LIGHT  = RGBColor(0x78, 0xA9, 0xCC)
ARC_LINE    = RGBColor(0x3D, 0x5A, 0x78)
INK         = RGBColor(0x11, 0x11, 0x11)
TINT_BLUE   = "E8F1F7"
TINT_PALE   = "F4F6F7"
BORDER_CLR  = "C6D9E5"
GREY        = RGBColor(0x68, 0x76, 0x81)
WHITE       = RGBColor(0xFF, 0xFF, 0xFF)
NAVY_FILL_HEX = "071F4D"
GOLD_HEX = "D8A542"
BLUE_MID_HEX = "3C78A8"
BORDER_HEX = "C6D9E5"

FONT = "Arial"

TARGET = "Antigua and Barbuda Special Economic Zone"
TARGET_SHORT = "ABSEZ"
ANALYST_NAME = "Michael W. Herman"
TITLE = "Chief Digital Officer"
FIRM_FIRST = "Web"
FIRM_REST = "7.0 Foundation"
FIRM_NAME = "Web 7.0 Foundation"
ANALYST_EMAIL = "mwherman@parallelspace.net"
ANALYST_LINKEDIN = "https://www.linkedin.com/in/mwherman/"
PUB_DATE = "December 17, 2026"

# ---------------------------------------------------------------------------
# LOW-LEVEL HELPERS
# ---------------------------------------------------------------------------

def set_cell_background(cell, hex_color):
    tcPr = cell._tc.get_or_add_tcPr()
    shd = OxmlElement('w:shd')
    shd.set(qn('w:val'), 'clear')
    shd.set(qn('w:color'), 'auto')
    shd.set(qn('w:fill'), hex_color)
    tcPr.append(shd)


def set_cell_margins(cell, top=4, start=4, bottom=4, end=4):
    tcPr = cell._tc.get_or_add_tcPr()
    tcMar = OxmlElement('w:tcMar')
    for tag, val in (('top', top), ('start', start), ('bottom', bottom), ('end', end)):
        node = OxmlElement(f'w:{tag}')
        node.set(qn('w:w'), str(val * 20))
        node.set(qn('w:type'), 'dxa')
        tcMar.append(node)
    tcPr.append(tcMar)


def set_table_borders_horizontal_only(table, color=BORDER_HEX, sz=4):
    tbl = table._tbl
    tblPr = tbl.tblPr
    borders = OxmlElement('w:tblBorders')
    for edge in ('top', 'bottom', 'insideH'):
        el = OxmlElement(f'w:{edge}')
        el.set(qn('w:val'), 'single')
        el.set(qn('w:sz'), str(sz))
        el.set(qn('w:space'), '0')
        el.set(qn('w:color'), color)
        borders.append(el)
    for edge in ('left', 'right', 'insideV'):
        el = OxmlElement(f'w:{edge}')
        el.set(qn('w:val'), 'none')
        el.set(qn('w:sz'), '0')
        el.set(qn('w:space'), '0')
        el.set(qn('w:color'), 'auto')
        borders.append(el)
    tblPr.append(borders)


def set_col_widths(table, widths_in):
    table.autofit = False
    for row in table.rows:
        for idx, w in enumerate(widths_in):
            row.cells[idx].width = Inches(w)
    for idx, w in enumerate(widths_in):
        table.columns[idx].width = Inches(w)


def add_run(paragraph, text, bold=False, color=INK, size=8, font=FONT, underline=False):
    run = paragraph.add_run(text)
    run.bold = bold
    run.italic = False
    run.underline = underline
    run.font.size = Pt(size)
    run.font.name = font
    run.font.color.rgb = color
    rPr = run._element.get_or_add_rPr()
    rFonts = rPr.find(qn('w:rFonts'))
    if rFonts is None:
        rFonts = OxmlElement('w:rFonts')
        rPr.append(rFonts)
    rFonts.set(qn('w:eastAsia'), font)
    return run


def add_hyperlink(paragraph, url, text, color=BLUE_MID, size=8, font=FONT):
    part = paragraph.part
    r_id = part.relate_to(url, 'http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink', is_external=True)
    hyperlink = OxmlElement('w:hyperlink')
    hyperlink.set(qn('r:id'), r_id)
    new_run = OxmlElement('w:r')
    rPr = OxmlElement('w:rPr')
    rFonts = OxmlElement('w:rFonts')
    rFonts.set(qn('w:ascii'), font)
    rFonts.set(qn('w:hAnsi'), font)
    rPr.append(rFonts)
    sz = OxmlElement('w:sz')
    sz.set(qn('w:val'), str(size * 2))
    rPr.append(sz)
    color_el = OxmlElement('w:color')
    color_el.set(qn('w:val'), '%02X%02X%02X' % (color[0], color[1], color[2]))
    rPr.append(color_el)
    u = OxmlElement('w:u')
    u.set(qn('w:val'), 'single')
    rPr.append(u)
    new_run.append(rPr)
    t = OxmlElement('w:t')
    t.text = text
    new_run.append(t)
    hyperlink.append(new_run)
    paragraph._p.append(hyperlink)
    return hyperlink


def set_paragraph_spacing(paragraph, before=0, after=4, line=None):
    pf = paragraph.paragraph_format
    pf.space_before = Pt(before)
    pf.space_after = Pt(after)
    if line:
        pf.line_spacing = line


def shade_paragraph(paragraph, hex_color):
    pPr = paragraph._p.get_or_add_pPr()
    shd = OxmlElement('w:shd')
    shd.set(qn('w:val'), 'clear')
    shd.set(qn('w:color'), 'auto')
    shd.set(qn('w:fill'), hex_color)
    pPr.append(shd)


def add_page_break(doc):
    doc.add_page_break()


def render_answer(cell, label, blocks):
    """Renders an AI-answer-engine answer as separate paragraphs/numbered items.
    blocks: list of (text, number_or_None). number_or_None: if an int, the
    paragraph is rendered as a numbered item ('N. ' bold ink prefix); if None,
    it is a plain paragraph. The label is bold-prefixed onto the first block
    only. No wording in 'text' is altered -- only where paragraph/number
    breaks fall is a formatting decision."""
    for i, (text, num) in enumerate(blocks):
        p = cell.add_paragraph()
        set_paragraph_spacing(p, before=0, after=4)
        if i == 0:
            add_run(p, label, bold=True, color=BLUE_MID, size=8)
        if num is not None:
            add_run(p, f"{num}. ", bold=True, color=INK, size=8)
        add_run(p, text, color=INK, size=8)


# ---------------------------------------------------------------------------
# HEADER / FOOTER
# ---------------------------------------------------------------------------

def set_header_footer(section):
    header = section.header
    header.is_linked_to_previous = False
    for p in list(header.paragraphs):
        p._p.getparent().remove(p._p)
    p = header.add_paragraph()
    pf = p.paragraph_format
    pf.space_after = Pt(0)
    tab_stops = p.paragraph_format.tab_stops
    tab_stops.add_tab_stop(Inches(6.5))
    add_run(p, f"{ANALYST_NAME} | EXECUTIVE PUBLICATION SERIES", bold=True, color=NAVY_TEXT, size=8)
    add_run(p, "\t")
    add_run(p, TARGET_SHORT.upper(), bold=True, color=BLUE_MID, size=8)

    p2 = header.add_paragraph()
    p2.paragraph_format.space_before = Pt(3)
    p2.paragraph_format.space_after = Pt(0)
    pPr = p2._p.get_or_add_pPr()
    pBdr = OxmlElement('w:pBdr')
    bottom = OxmlElement('w:bottom')
    bottom.set(qn('w:val'), 'single')
    bottom.set(qn('w:sz'), '10')
    bottom.set(qn('w:space'), '1')
    bottom.set(qn('w:color'), BLUE_MID_HEX)
    pBdr.append(bottom)
    pPr.append(pBdr)

    footer = section.footer
    footer.is_linked_to_previous = False
    for p in list(footer.paragraphs):
        p._p.getparent().remove(p._p)
    fp = footer.add_paragraph()
    fp.alignment = WD_ALIGN_PARAGRAPH.CENTER
    add_run(fp, f"{ANALYST_NAME} | {TITLE} | Comprehensive Outside-In GTM Perspective | Page ", color=GREY, size=8)
    run = fp.add_run()
    fldChar1 = OxmlElement('w:fldChar'); fldChar1.set(qn('w:fldCharType'), 'begin')
    instrText = OxmlElement('w:instrText'); instrText.set(qn('xml:space'), 'preserve'); instrText.text = 'PAGE'
    fldChar2 = OxmlElement('w:fldChar'); fldChar2.set(qn('w:fldCharType'), 'end')
    run._r.append(fldChar1); run._r.append(instrText); run._r.append(fldChar2)
    run.font.size = Pt(8.5); run.font.name = FONT; run.font.color.rgb = INK


# ---------------------------------------------------------------------------
# SECTION HEADING BLOCK (gold square + navy box)
# ---------------------------------------------------------------------------

def add_section_heading(doc, roman, title, question):
    table = doc.add_table(rows=1, cols=2)
    table.autofit = False
    table.alignment = WD_TABLE_ALIGNMENT.LEFT
    row = table.rows[0]
    row.height = Inches(0.8)
    cell_gold, cell_navy = row.cells[0], row.cells[1]
    cell_gold.width = Inches(0.47)
    cell_navy.width = Inches(6.54)
    set_cell_background(cell_gold, GOLD_HEX)
    set_cell_background(cell_navy, NAVY_FILL_HEX)
    cell_gold.vertical_alignment = WD_ALIGN_VERTICAL.CENTER
    p = cell_gold.paragraphs[0]
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    add_run(p, roman, bold=True, color=NAVY_TEXT, size=18)

    set_cell_margins(cell_navy, top=8, start=9, bottom=4, end=6)
    p1 = cell_navy.paragraphs[0]
    set_paragraph_spacing(p1, before=0, after=1)
    add_run(p1, f"SECTION {roman} |", bold=True, color=BLUE_LIGHT, size=8.5)
    p2 = cell_navy.add_paragraph()
    set_paragraph_spacing(p2, before=0, after=1)
    add_run(p2, title, bold=True, color=WHITE, size=17)
    p3 = cell_navy.add_paragraph()
    set_paragraph_spacing(p3, before=0, after=0)
    add_run(p3, question, bold=False, color=WHITE, size=8.5)
    set_table_borders_none(table)
    doc.add_paragraph().paragraph_format.space_after = Pt(2)
    return table


def set_table_borders_none(table):
    tbl = table._tbl
    tblPr = tbl.tblPr
    borders = OxmlElement('w:tblBorders')
    for edge in ('top', 'bottom', 'left', 'right', 'insideH', 'insideV'):
        el = OxmlElement(f'w:{edge}')
        el.set(qn('w:val'), 'none')
        el.set(qn('w:sz'), '0')
        el.set(qn('w:space'), '0')
        el.set(qn('w:color'), 'auto')
        borders.append(el)
    tblPr.append(borders)


def plain_subheading(doc, text):
    p = doc.add_paragraph()
    set_paragraph_spacing(p, before=10, after=6)
    add_run(p, text, bold=True, color=NAVY_TEXT, size=16)
    return p


def body_para(doc, text_runs, space_after=6):
    """text_runs: list of (text, bold, color, size) tuples, or a single string."""
    p = doc.add_paragraph()
    set_paragraph_spacing(p, before=0, after=space_after)
    if isinstance(text_runs, str):
        add_run(p, text_runs, color=INK, size=8)
    else:
        for (t, b, c, s) in text_runs:
            add_run(p, t, bold=b, color=c, size=s)
    return p


def grey_transition(doc, text):
    p = doc.add_paragraph()
    set_paragraph_spacing(p, before=4, after=10)
    add_run(p, text, color=GREY, size=8)
    return p


# ---------------------------------------------------------------------------
# GOLD-BAR BOX (callout)
# ---------------------------------------------------------------------------

def gold_bar_box(doc, label, body_text, tint=TINT_BLUE):
    table = doc.add_table(rows=1, cols=2)
    table.autofit = False
    row = table.rows[0]
    bar_cell, content_cell = row.cells[0], row.cells[1]
    bar_cell.width = Inches(0.078)
    content_cell.width = Inches(6.92)
    set_cell_background(bar_cell, GOLD_HEX)
    set_cell_background(content_cell, tint)
    set_cell_margins(content_cell, top=5, start=5, bottom=5, end=5)
    set_cell_margins(bar_cell, top=0, start=0, bottom=0, end=0)
    p = content_cell.paragraphs[0]
    set_paragraph_spacing(p, before=0, after=0)
    add_run(p, f"{label} | ", bold=True, color=BLUE_MID, size=8)
    add_run(p, body_text, bold=False, color=INK, size=8)
    set_table_borders_none(table)
    doc.add_paragraph().paragraph_format.space_after = Pt(2)
    return table


def gold_bar_box_bullets(doc, label, intro, bullets, tint=TINT_BLUE):
    """Gold-bar box whose body is an inline 'LABEL | intro' paragraph followed
    by a nested bullet list. bullets: list of (text, level) tuples, level 0 or
    1 (1 = nested/indented). No wording is altered -- only where bullet/level
    breaks fall is a formatting decision."""
    table = doc.add_table(rows=1, cols=2)
    table.autofit = False
    row = table.rows[0]
    bar_cell, content_cell = row.cells[0], row.cells[1]
    bar_cell.width = Inches(0.078)
    content_cell.width = Inches(6.92)
    set_cell_background(bar_cell, GOLD_HEX)
    set_cell_background(content_cell, tint)
    set_cell_margins(content_cell, top=5, start=5, bottom=5, end=5)
    set_cell_margins(bar_cell, top=0, start=0, bottom=0, end=0)
    p = content_cell.paragraphs[0]
    set_paragraph_spacing(p, before=0, after=5)
    add_run(p, f"{label} | ", bold=True, color=BLUE_MID, size=8)
    add_run(p, intro, bold=False, color=INK, size=8)
    for text, level in bullets:
        bp = content_cell.add_paragraph()
        indent = 0.18 + (level * 0.2)
        bp.paragraph_format.left_indent = Inches(indent)
        set_paragraph_spacing(bp, before=0, after=4)
        bullet_char = "\u2022" if level == 0 else "\u25E6"
        add_run(bp, f"{bullet_char} ", bold=True, color=GOLD if level == 0 else BLUE_MID, size=8)
        add_run(bp, text, bold=False, color=INK, size=8)
    set_table_borders_none(table)
    doc.add_paragraph().paragraph_format.space_after = Pt(2)
    return table


def gold_bar_box_multi(doc, caption, lines, tint=TINT_PALE):
    """lines: list of (label, body) tuples; caption rendered plain above them, all inside one gold bar."""
    table = doc.add_table(rows=1, cols=2)
    table.autofit = False
    row = table.rows[0]
    bar_cell, content_cell = row.cells[0], row.cells[1]
    bar_cell.width = Inches(0.078)
    content_cell.width = Inches(6.92)
    set_cell_background(bar_cell, GOLD_HEX)
    set_cell_background(content_cell, tint)
    set_cell_margins(content_cell, top=6, start=6, bottom=6, end=6)
    set_cell_margins(bar_cell, top=0, start=0, bottom=0, end=0)
    p0 = content_cell.paragraphs[0]
    set_paragraph_spacing(p0, before=0, after=5)
    add_run(p0, caption, bold=True, color=NAVY_TEXT, size=9)
    for (label, body) in lines:
        p = content_cell.add_paragraph()
        set_paragraph_spacing(p, before=0, after=4)
        add_run(p, f"{label}: ", bold=True, color=BLUE_MID, size=8)
        add_run(p, body, bold=False, color=INK, size=8)
    set_table_borders_none(table)
    doc.add_paragraph().paragraph_format.space_after = Pt(2)
    return table


# ---------------------------------------------------------------------------
# DEFAULT TABLE (8/9/10/11 style)
# ---------------------------------------------------------------------------

def default_table(doc, headers, rows, col_widths, bold_cols=1):
    ncols = len(headers)
    table = doc.add_table(rows=1, cols=ncols)
    table.autofit = False
    hdr = table.rows[0]
    for i, h in enumerate(headers):
        set_cell_background(hdr.cells[i], NAVY_FILL_HEX)
        set_cell_margins(hdr.cells[i])
        p = hdr.cells[i].paragraphs[0]
        set_paragraph_spacing(p, before=0, after=0)
        add_run(p, h, bold=True, color=WHITE, size=8)
    for ridx, rowdata in enumerate(rows):
        row = table.add_row()
        tint = TINT_BLUE if ridx % 2 == 0 else TINT_PALE
        for cidx, val in enumerate(rowdata):
            cell = row.cells[cidx]
            set_cell_background(cell, tint)
            set_cell_margins(cell)
            p = cell.paragraphs[0]
            set_paragraph_spacing(p, before=0, after=0)
            is_bold = cidx < bold_cols
            add_run(p, val, bold=is_bold, color=NAVY_TEXT, size=8)
    set_table_borders_horizontal_only(table)
    set_col_widths(table, col_widths)
    doc.add_paragraph().paragraph_format.space_after = Pt(4)
    return table


def label_column_table(doc, rows):
    table = doc.add_table(rows=0, cols=2)
    table.autofit = False
    for (label, value) in rows:
        row = table.add_row()
        c0, c1 = row.cells[0], row.cells[1]
        set_cell_background(c0, NAVY_FILL_HEX)
        set_cell_margins(c0); set_cell_margins(c1)
        p0 = c0.paragraphs[0]
        set_paragraph_spacing(p0, before=0, after=0)
        add_run(p0, label, bold=True, color=WHITE, size=8.5)
        p1 = c1.paragraphs[0]
        set_paragraph_spacing(p1, before=0, after=0)
        add_run(p1, value, bold=False, color=NAVY_TEXT, size=8.5)
    set_table_borders_horizontal_only(table)
    set_col_widths(table, [1.65, 5.33])
    doc.add_paragraph().paragraph_format.space_after = Pt(4)
    return table


def paired_column_table(doc, label_left, label_right, content_left, content_right, numbered_right=False, numbered_left=None):
    """content_left/content_right: a plain string (rendered as one paragraph),
    or a list of strings (rendered as separate numbered paragraphs -- numbers
    only, no bullet characters, per this report's house convention for
    genuinely enumerable evidence items). A list is numbered automatically;
    numbered_left/numbered_right only need to be set False to force a list to
    render as plain un-numbered stacked paragraphs instead."""
    table = doc.add_table(rows=2, cols=2)
    table.autofit = False
    r0, r1 = table.rows[0], table.rows[1]
    for cell, lbl in ((r0.cells[0], label_left), (r0.cells[1], label_right)):
        set_cell_background(cell, TINT_BLUE)
        set_cell_margins(cell)
        p = cell.paragraphs[0]
        set_paragraph_spacing(p, before=0, after=0)
        add_run(p, lbl, bold=True, color=BLUE_MID, size=8)

    left_numbered = numbered_left if numbered_left is not None else isinstance(content_left, list)

    def render_cell(cell, content, use_numbers):
        set_cell_background(cell, TINT_PALE)
        set_cell_margins(cell)
        if isinstance(content, list):
            first = True
            for i, item in enumerate(content, 1):
                p = cell.paragraphs[0] if first else cell.add_paragraph()
                first = False
                set_paragraph_spacing(p, before=0, after=4)
                if use_numbers:
                    add_run(p, f"{i}. ", bold=True, color=INK, size=8)
                add_run(p, item, bold=False, color=INK, size=8)
        else:
            p = cell.paragraphs[0]
            set_paragraph_spacing(p, before=0, after=0)
            add_run(p, content, bold=False, color=INK, size=8)

    render_cell(r1.cells[0], content_left, use_numbers=left_numbered)
    render_cell(r1.cells[1], content_right, use_numbers=numbered_right)

    set_table_borders_horizontal_only(table)
    set_col_widths(table, [3.49, 3.49])
    doc.add_paragraph().paragraph_format.space_after = Pt(4)
    return table


# ---------------------------------------------------------------------------
# SECTION II FINDING ROW
# ---------------------------------------------------------------------------

def finding_row(doc, number, headline, evidence, why, alt, impl_label, impl_body):
    table = doc.add_table(rows=1, cols=2)
    table.autofit = False
    row = table.rows[0]
    num_cell, content_cell = row.cells[0], row.cells[1]
    num_cell.width = Inches(0.43)
    content_cell.width = Inches(6.57)
    set_cell_background(num_cell, BLUE_MID_HEX)
    set_cell_background(content_cell, TINT_BLUE)
    num_cell.vertical_alignment = WD_ALIGN_VERTICAL.CENTER
    p = num_cell.paragraphs[0]
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    add_run(p, str(number), bold=True, color=WHITE, size=16)

    set_cell_margins(content_cell, top=5, start=5, bottom=5, end=5)
    p1 = content_cell.paragraphs[0]
    set_paragraph_spacing(p1, before=0, after=4)
    add_run(p1, headline, bold=True, color=NAVY_TEXT, size=13)

    p2 = content_cell.add_paragraph()
    set_paragraph_spacing(p2, before=0, after=4)
    add_run(p2, "EVIDENCE AND INTERPRETATION. ", bold=True, color=BLUE_MID, size=8)
    add_run(p2, evidence, bold=False, color=INK, size=8)

    p3 = content_cell.add_paragraph()
    set_paragraph_spacing(p3, before=0, after=4)
    add_run(p3, "WHY IT MATTERS. ", bold=True, color=BLUE_MID, size=8)
    add_run(p3, why, bold=False, color=INK, size=8)

    p4 = content_cell.add_paragraph()
    set_paragraph_spacing(p4, before=0, after=4)
    add_run(p4, "CREDIBLE ALTERNATIVE. ", bold=True, color=BLUE_MID, size=8)
    add_run(p4, alt, bold=False, color=INK, size=8)

    p5 = content_cell.add_paragraph()
    set_paragraph_spacing(p5, before=0, after=0)
    add_run(p5, f"{impl_label} ", bold=True, color=INK, size=8)
    add_run(p5, impl_body, bold=False, color=INK, size=8)

    set_table_borders_none(table)
    return table


# ---------------------------------------------------------------------------
# COVER PAGE
# ---------------------------------------------------------------------------

def build_cover(doc):
    section = doc.sections[0]
    section.page_width = Inches(8.5)
    section.page_height = Inches(11)
    section.left_margin = Inches(0.55)
    section.right_margin = Inches(0.55)
    section.top_margin = Inches(0.42)
    section.bottom_margin = Inches(0.5)

    masthead = doc.add_table(rows=1, cols=2)
    masthead.autofit = False
    row = masthead.rows[0]
    row.height = Inches(1.75)
    avatar_cell, text_cell = row.cells[0], row.cells[1]
    avatar_cell.width = Inches(2.3)
    text_cell.width = Inches(4.95)
    set_cell_background(avatar_cell, NAVY_FILL_HEX)
    set_cell_background(text_cell, NAVY_FILL_HEX)
    avatar_cell.vertical_alignment = WD_ALIGN_VERTICAL.CENTER
    p = avatar_cell.paragraphs[0]
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    AVATAR_IMG = os.path.join(os.path.dirname(os.path.abspath(__file__)), "avatar_circle.png")
    if os.path.exists(AVATAR_IMG):
        p.add_run().add_picture(AVATAR_IMG, width=Inches(92/72), height=Inches(92/72))
    else:
        add_run(p, "MWH", bold=True, color=NAVY_TEXT, size=16)

    set_cell_margins(text_cell, top=10, start=10, bottom=10, end=15)
    text_cell.vertical_alignment = WD_ALIGN_VERTICAL.CENTER
    p1 = text_cell.paragraphs[0]
    p1.alignment = WD_ALIGN_PARAGRAPH.RIGHT
    add_run(p1, FIRM_FIRST, bold=True, color=WHITE, size=11)
    add_run(p1, FIRM_REST, bold=True, color=GOLD, size=11)
    p2 = text_cell.add_paragraph()
    p2.alignment = WD_ALIGN_PARAGRAPH.RIGHT
    add_run(p2, TITLE, bold=True, color=WHITE, size=11)
    p3 = text_cell.add_paragraph()
    p3.alignment = WD_ALIGN_PARAGRAPH.RIGHT
    add_run(p3, "Jurisdictional GTM  •  Investment Zones  •  AI-Enabled Due Diligence", bold=True, color=GOLD, size=9)
    set_table_borders_none(masthead)

    doc.add_paragraph().paragraph_format.space_after = Pt(10)

    pk = doc.add_paragraph()
    add_run(pk, f"{TARGET_SHORT}  |  {PUB_DATE}", bold=True, color=BLUE_MID, size=9)

    h1 = doc.add_paragraph()
    set_paragraph_spacing(h1, before=4, after=2)
    add_run(h1, TARGET_SHORT, bold=True, color=NAVY_TEXT, size=23.5)

    h2 = doc.add_paragraph()
    set_paragraph_spacing(h2, before=0, after=6)
    add_run(h2, "Comprehensive Outside-In GTM Perspective", bold=True, color=NAVY_TEXT, size=21.5)

    desc = doc.add_paragraph()
    set_paragraph_spacing(desc, before=0, after=10)
    add_run(desc, "A contested Caribbean special-economic-zone jurisdiction evaluated as a prospective technology-partnership counterparty.", color=GREY, size=10.5)

    meta_rows = [
        ("PREPARED FOR", "Prospective technology partner evaluating ABSEZ"),
        ("PREPARED BY", f"{ANALYST_NAME}, {TITLE}, {FIRM_NAME}"),
        ("PUBLICATION DATE", PUB_DATE),
        ("EVIDENCE BASIS", "Public sources only -- government statutes/gazettes, press reporting, zone-operated websites, independent data/ranking sources, and one live AI-discoverability test"),
    ]
    mt = doc.add_table(rows=0, cols=2)
    mt.autofit = False
    for (label, value) in meta_rows:
        row = mt.add_row()
        c0, c1 = row.cells[0], row.cells[1]
        set_cell_margins(c0, top=4, start=0, bottom=4, end=4)
        set_cell_margins(c1, top=4, start=0, bottom=4, end=0)
        p0 = c0.paragraphs[0]
        set_paragraph_spacing(p0, before=0, after=0)
        add_run(p0, label, bold=True, color=NAVY_TEXT, size=8)
        p1 = c1.paragraphs[0]
        set_paragraph_spacing(p1, before=0, after=0)
        add_run(p1, value, bold=False, color=NAVY_TEXT, size=8)
    set_table_borders_horizontal_only(mt)
    set_col_widths(mt, [1.95, 5.03])
    doc.add_paragraph().paragraph_format.space_after = Pt(8)

    kicker(doc, "COMPANY CONTEXT")
    body_para(doc, "ABSEZ is a 37-square-kilometer special economic zone on Antigua's Crabbs Peninsula and Mercers Creek Division, created by a 2015 statute and licensed since 2015 to Yida International Investment Holdings Antigua Limited, a China-linked developer. The licence was briefly re-assigned in 2024 to a newly incorporated rival group, Special Economic Zone Holdings (SEZH), then restored to Yida in 2025 after SEZH \"failed to perform,\" per Prime Minister Gaston Browne's own account to Parliament. A 2026 Amendment Act tightened AML oversight and expanded permitted activity categories from 20 to 35, including crypto operations. In August 2026 the licensee, Yida Zhang, was shot at the zone's Crabbs Peninsula compound.", space_after=8)

    kicker(doc, "PURPOSE")
    body_para(doc, "This report develops an outside-in hypothesis of who ABSEZ's go-to-market visibly targets, how well its public presentation serves that audience, and what a prospective technology partner should verify internally before engaging -- using only evidence publicly available as of December 2026.", space_after=8)

    kicker(doc, "HOW TO READ THIS REPORT")
    body_para(doc, "Each section builds toward a specific judgment; Section VI lists every source relied upon.", space_after=6)

    how_rows = [
        ("EXECUTIVE SUMMARY", "The report's top-level judgment on ABSEZ's apparent ICP and GTM fitness."),
        ("I. ICP SUMMARY", "Best-fit counterparties, buyer roles, and the material boundary on what can be known."),
        ("II. PRINCIPAL VISIBLE GTM FINDINGS", "Five evidence-based findings on ABSEZ's current go-to-market posture."),
        ("III. UNDERLYING THEMES", "Four cross-cutting themes, including an AI-discoverability test."),
        ("IV. DETAILED ICP ANALYSIS", "Structured tables on targetable ICP, classification, priority signals, buying system, and negative fit."),
        ("V. AREAS FOR FOCUSED INQUIRY", "Five questions requiring internal/direct verification before engagement."),
        ("VI. RESEARCH SCOPE AND SOURCES", "Evidence categories, treatment, limitations, and the full source list."),
        ("APPENDIX A", "Full verbatim transcript of every live AI-discoverability test query run for this report (six queries total)."),
        ("APPENDIX B", "Backgrounder on Danny Allen Fieldberg, Medicine Hat, Alberta -- a named outreach contact."),
        ("APPENDIX C", "Backgrounder on Will Meagher / Avelon (+1 845-549-5302) -- a named outreach contact and the avelon.ag reseller site."),
    ]
    default_table(doc, ["SECTION", "WHAT IT CONTAINS"], how_rows, [2.1, 4.88], bold_cols=1)

    doc.add_paragraph().paragraph_format.space_after = Pt(4)


def kicker(doc, text):
    p = doc.add_paragraph()
    set_paragraph_spacing(p, before=8, after=3)
    add_run(p, text, bold=True, color=BLUE_MID, size=9)
    return p


# ---------------------------------------------------------------------------
# BUILD DOCUMENT
# ---------------------------------------------------------------------------

def main():
    doc = Document()
    style = doc.styles['Normal']
    style.font.name = FONT
    style.font.size = Pt(8)

    build_cover(doc)

    # set header/footer from here on (section already created on cover; add new section)
    # Use the same section but headers appear starting conceptually at "Executive Summary" --
    # since Word applies header/footer per-section, and cover has no header, we add a section break.
    new_section = doc.add_section(WD_SECTION.CONTINUOUS)
    new_section.left_margin = Inches(0.55)
    new_section.right_margin = Inches(0.55)
    new_section.top_margin = Inches(0.15)
    new_section.bottom_margin = Inches(0.2)
    set_header_footer(new_section)

    # EXECUTIVE SUMMARY
    plain_subheading(doc, "EXECUTIVE SUMMARY")
    body_para(doc, "Antigua and Barbuda Special Economic Zone (ABSEZ) presents, on public evidence, less as a company with a go-to-market motion than as a jurisdiction whose licence-holder, legal perimeter, and even public-facing brand have changed hands repeatedly since 2015. The zone's statutory licence sits with Yida International Investment Holdings Antigua Limited, restored by the Antigua and Barbuda government in 2025 after a rival operator (Special Economic Zone Holdings, or SEZH) failed to complete a planned acquisition. Two separate websites -- absez.ag and ab.sez.ag -- currently present materially different pictures of the zone: one a government-adjacent tourism/trade framing with named Antiguan officials on an advisory board, the other an unbranded \"institutional capital\" pitch emphasizing digital-asset infrastructure, structured finance, and real-world-asset tokenization, with no named leadership team visible anywhere on the site.")
    body_para(doc, "For a prospective technology partner, the apparent best fit is narrow: entities seeking a tax-free jurisdictional wrapper for digital-asset, fintech, or tokenization infrastructure, able to tolerate governance discontinuity, ownership opacity, and reputational exposure tied to an unresolved $850 million civil suit and an August 2026 shooting of the licensee on zone grounds. Firms requiring predictable counterparties, verifiable operating history, or insulation from geopolitical scrutiny of China-linked Caribbean investment are a poor fit. The material boundary on this report: nothing in the public record establishes ABSEZ's actual tenant base, operating revenue, or technology-sector track record; the zone's own promotional sites make claims about licensing process and sector scope that cannot be independently verified against any named operating company.", space_after=10)

    add_page_break(doc)

    # SECTION I -- ICP SUMMARY
    add_section_heading(doc, "I", "ICP SUMMARY", "Who does ABSEZ appear to target, and who actually fits?")

    gold_bar_box(doc, "APPARENT ICP",
        "Public materials point to two overlapping but distinct audiences: (a) general international investors/entrepreneurs across finance, technology, logistics, tourism, and now cannabis and casino operations (per absez.ag and the zone's contact-form \"Interested In\" list), and (b) institutional capital allocators specifically in digital-asset infrastructure, structured finance, environmental markets, and real-world-asset tokenization (per ab.sez.ag). A technology partner evaluating ABSEZ is implicitly being sold the second profile -- a licensing jurisdiction for digital-asset and fintech infrastructure -- though the zone's own site content never names a single operating technology tenant.",
        tint=TINT_BLUE)

    gold_bar_box_multi(doc, "EXECUTIVE ICP SUMMARY", [
        ("BEST-FIT ACCOUNTS", "Digital-asset platforms, stablecoin/tokenization issuers, and structured-finance vehicles seeking a tax-free statutory wrapper and willing to accept an unresolved ownership/governance history; CBI-linked real-estate and hospitality developers; logistics/free-trade operators able to use the original 1994 FTPZ regime (a separate, older, more stable statutory zone) rather than the newer SEZ Act 2015 regime."),
        ("BUYER ROLES", "On the ABSEZ side: the Minister of Tourism, Civil Aviation, Transportation and Investment (zone Advisory Board chair), the Comptroller of Customs, and whichever private entity currently holds the Licence Order (Yida as of the 2025 restoration). On the prospective-partner side: general counsel/compliance leads assessing jurisdictional risk, and business-development leads evaluating tax/licensing economics -- rarely, on public evidence, a technical/engineering counterpart."),
        ("BUYING SIGNALS", "The 2026 SEZ Amendment Act's AML tightening and functional-category expansion to 35 categories (including crypto operations and exchanges) signal an active attempt to formalize the zone for financial/digital-asset tenants; PM Browne's May 2026 announcement of a further US$100 million Yida commitment signals continued government backing of the incumbent licensee despite its uneven track record."),
        ("WHO YOU SAY YOU TARGET VS WHO APPEARS TO FIT BEST", "ab.sez.ag's language (\"institutional capital,\" \"regulated capital systems,\" \"digital asset governance\") targets sophisticated financial institutions; the zone's actual, verifiable track record -- a sole restored Chinese licensee, a disputed 2024 ownership attempt, a shooting of the principal in 2026 -- better fits opportunistic, risk-tolerant capital rather than regulated institutional allocators, who typically require governance stability ABSEZ has not yet demonstrated."),
        ("WHO NOT TO TARGET", "Regulated financial institutions subject to correspondent-banking AML scrutiny, publicly listed technology companies with reputational-risk policies on China-linked SEZs, and any partner requiring short licensing timelines, since the zone's own FAQ states licensing takes 30-60 days contingent on documentation completeness -- itself unverified against any named completed case."),
    ])

    gold_bar_box(doc, "MATERIAL BOUNDARY",
        "Two load-bearing claims in this report rest on a single primary legal source each, not independently corroborated beyond press summaries of the same instrument: (1) that the 2025 licence restoration to Yida followed SEZH's failure to pay/perform rests principally on Statutory Instrument No. 10 of 2025 and PM Browne's parliamentary remarks as reported by Antigua Observer -- no SEZH-side account was found; (2) the claim that ab.sez.ag and absez.ag are operated by different parties or reflect different eras of the zone's marketing is an inference from stylistic and substantive differences between the two sites, not a confirmed corporate-registry fact. No public source discloses ABSEZ's actual tenant roster, revenue, or jobs created inside the zone -- the UNIDO industrial-park registry entry for ABSEZ lists every operational/investment/governance field as \"No details found.\"",
        tint=TINT_BLUE)

    grey_transition(doc, "Detailed ICP analysis, including structural classification and negative-fit screening, follows in Section IV.")

    add_page_break(doc)

    # SECTION II -- FINDINGS
    add_section_heading(doc, "II", "PRINCIPAL VISIBLE GTM FINDINGS", "What does ABSEZ's visible go-to-market actually show?")

    finding_row(doc, 1, "Two inconsistent public-facing sites claim the ABSEZ brand, with no reconciling disclosure.",
        "absez.ag (2024-era WordPress site) presents a general investment-promotion page with named government officials on an advisory board and sector language spanning financial services, technology, and logistics. ab.sez.ag (a 2026-dated Divi/WordPress build) presents a narrower \"institutional capital\" pitch centered on digital assets, structured finance, and tokenization, with no named individuals anywhere -- governance descriptions use only institutional nouns (\"our regulatory team,\" \"our strategic advisors\"). A disprove-oriented search for evidence that ab.sez.ag is simply Yida's own later rebrand (rather than a separate operator's site) returned no confirming or denying primary source; ABIPCO corporate records for the 2024 rival entity (SEZH) could not be obtained due to a reported missing incorporation file (per Island Press Box, March 2024).",
        "A prospective technology partner cannot currently determine, from the public internet alone, which entity actually controls zone licensing or whether ab.sez.ag's marketed sectors (digital assets, RWA tokenization) are backed by any licensed operating authority distinct from the Yida licence restored in 2025.",
        "Credible alternative, checked by a disprove-oriented search: ab.sez.ag may simply be Yida International's own newer, more specialized marketing site for the digital-asset/finance vertical of a single zone it still controls -- the two sites may be sequential, not competing. No source was found that names ab.sez.ag's registrant or confirms either reading; the finding is stated as an open discoverability and governance-clarity problem, not a confirmed dual-control claim.",
        "Executive implication.", "Before any engagement, a partner should request the current, government-issued Licence Order number and confirm in writing which legal entity and website are authoritative for licensing terms.")

    finding_row(doc, 2, "The zone's licensing authority has changed hands at least twice since 2015, with the most recent change reversed within roughly a year.",
        "Yida received the original 2015 SEZ licence; a 2024 Statutory Instrument transferred ~749 acres (Gilberts, Crabbs Peninsula, St. Phillip's North) to Special Economic Zone Holdings (SEZH), a company registered in Antigua in January 2024; by Statutory Instrument No. 10 of 2025, the government retransferred the Licence Order back to Yida after, per PM Browne's parliamentary statement, the Chinese entity (SEZH) \"failed\" to complete payment, having paid US$500,000 in licence fees first.",
        "Governance discontinuity of this kind is a direct commercial risk for any technology partner relying on a long-dated licence, lease, or regulatory commitment -- contractual counterpart identity itself has proven unstable within the past 24 months.",
        "Credible alternative, checked by a disprove-oriented search: the government's framing (\"we did not lose anything... we gain half a million US dollars\") and the 2026 SEZ Amendment Act's added disclosure/AML requirements suggest the state is actively tightening oversight in response to this exact instability, which could mean the next change of control is less likely to repeat the 2024 pattern. No evidence was found either confirming or refuting that the 2026 amendments have yet been tested against a real licensing dispute.",
        "Executive implication.", "Treat licensee identity as a variable to reconfirm at signing, not a settled fact; build a licence-continuity representation and a termination-for-licence-revocation clause into any agreement.")

    finding_row(doc, 3, "A named tenant does exist -- but the one documented case is a soured landlord-tenant dispute, and Antigua in fact licenses a second, separate SEZ whose own investors are litigating against Yida.",
        "A January 2022 Antigua Observer report (\"Hurst says lawsuit between investors behind country's two special economic zones will be settled soon\") establishes that Yida International Investment Antigua Limited -- ABSEZ's own operator -- sued Western Imperial Capital Limited (doing business as Western Imperial Medical University), the operator of a second, separate Antigua and Barbuda SEZ near Jennings, over unpaid rent on several villas Yida had constructed at Coconut Hall inside ABSEZ: a one-year lease signed June 18, 2021 at US$100,000 upfront plus US$300,000/quarter (later reduced 50%), on which Western Imperial paid only US$125,000 against roughly US$425,000 owed by January 2022, prompting Yida itself to sue its own tenant. The Prime Minister's Chief of Staff, Lionel Hurst, predicted an out-of-court settlement (\"these are wealthy people who are not interested in lawsuits\"); no public source confirms whether that settlement occurred or on what terms. This is, on the evidence reviewed, the only named, dated instance of an actual paying tenant occupying built space inside ABSEZ -- and it ended in default and litigation within roughly six months. Separately, the UNIDO Investment Promotion Portal's industrial-park entry for ABSEZ -- a third-party, EU/ACP-funded registry rather than ABSEZ's own marketing -- lists \"No details found\" for developed surface space, tenant counts, FTE jobs created, capital invested by tenants, ISO certifications, water/power/bandwidth capacity, and leasable space; its only populated fields are \"Operating Status: Under Construction/Development\" and \"Park/Zone Management Modality: Public.\"",
        "A technology partner cannot point to a single verified, currently performing tenant relationship inside ABSEZ as positive proof-of-concept; the one documented tenant case instead illustrates collection risk and contract enforcement difficulty even for the zone's own operator, against a counterparty (a second SEZ's operator) that is itself a licensed government counterparty -- a weaker signal for a technology partner's own prospective lease or licence terms, not a stronger one.",
        "Credible alternative, checked by a disprove-oriented search: a one-off villa-rental dispute between two SEZ operators is a narrow commercial disagreement, not necessarily evidence that ABSEZ cannot support a differently-structured, better-drafted tenancy; Hurst's own framing suggests both sides had incentive to settle quietly rather than litigate, and no public source indicates the dispute escalated beyond this single filing. Separately, UNIDO registries are frequently populated by self-reported submissions the operator never completed, rather than evidence of zero physical development -- construction and port-revenue activity reported by PM Browne (100+ containers imported in 2017 alone) indicates some physical build-out exists even though it is not captured in this particular registry.",
        "Executive implication.", "Request Yida's current rent-roll and any settlement terms from the Western Imperial dispute directly, and commission an independent site visit or third-party infrastructure audit, before relying on any capacity or tenancy claim made only on absez.ag or ab.sez.ag.")

    finding_row(doc, 4, "The zone's public reputation is dominated by litigation, environmental controversy, and a 2026 shooting of its principal licensee -- not by customer or tenant proof.",
        "Public record includes: a 2023 High Court asset freeze on Yida Zhang over a US$5.4 million debt to Lux Locations; an ongoing US$850 million civil suit by Heskey Capital LLC (a six-generation Antiguan family firm) alleging breach of contract and fraudulent conduct tied to a 2022 land-transfer deal; sustained opposition from the United Progressive Party and the Environmental Awareness Group over mangrove destruction in a protected marine reserve; and the August 2026 shooting of Yida Zhang at the Crabbs Peninsula compound during what was reported as an apparent robbery.",
        "None of this directly proves the zone is unsuitable for a technology licensing deal, but it establishes that the dominant third-party narrative about ABSEZ is risk and controversy, not commercial proof-of-concept -- which shapes counterparty due diligence, insurer and banking-correspondent comfort, and board-level risk appetite for any partner.",
        "Credible alternative, checked by a disprove-oriented search: the Development Control Authority's November 2025 notice stating Yida's master plan \"meets environmental and development standards\" and that mangroves remain \"undisturbed\" is a genuine, dated, government-sourced counter-narrative; it does not resolve the Heskey litigation or the shooting but shows the government continues to certify the project's compliance status as of late 2025.",
        "Executive implication.", "Any partner should request the DCA's underlying compliance documentation directly and independently confirm the Heskey litigation's current status before relying on either narrative.")

    finding_row(doc, 5, "ABSEZ's digital-asset/fintech positioning is not corroborated by any named licensed fintech or digital-asset tenant, and independent crypto-jurisdiction rankings do not include Antigua in their assessed technology-infrastructure tier.",
        "ab.sez.ag markets \"Digital Assets: Secure and compliant digital ecosystems\" and claims a licensing pathway, but no named licensee, case study, or regulator confirmation was found anywhere in the public record for a digital-asset business operating inside ABSEZ specifically (as distinct from Antigua and Barbuda's separate, government-wide Digital Assets Business Act). An independent ranking (CitizenX's Crypto Freedom Index, December 2026) scores Antigua and Barbuda nationally at 35/70, driven almost entirely by tax (8/10) and immigration/CBI (8/10) scores, with institutions scored 2/10 and adoption 1/10 -- \"essentially no local crypto economy: no meaningful exchange presence, no crypto banking, a handful of merchants\" -- and that ranking assesses the whole country, not ABSEZ as a distinct zone.",
        "A technology partner evaluating ABSEZ specifically for digital-asset infrastructure is relying on marketing language not yet matched by any independent evidence of a functioning digital-asset ecosystem anywhere in Antigua and Barbuda, let alone inside the zone.",
        "Credible alternative, checked by a disprove-oriented search: the 2026 SEZ Amendment Act's addition of \"crypto operations and exchange\" as a newly permitted functional category (up from 20 to 35 categories) shows regulatory intent is recent and still forming -- absence of current tenants does not preclude the framework eventually attracting them, and Caribbean peers (Bahamas' DARE Act, Bermuda's DABA) took several years between statute and visible adoption.",
        "Executive implication.", "Do not treat ABSEZ's digital-asset marketing as evidence of an existing ecosystem; price the engagement as a first-mover bet on a framework, not a proven market.")

    gold_bar_box(doc, "GOVERNING COMMERCIAL TENSION",
        "ABSEZ's go-to-market tension is structural: the zone is simultaneously trying to present as a mature, government-backed institutional jurisdiction (absez.ag's named advisory board, statutory tax waivers) and as a next-generation digital-asset/RWA hub (ab.sez.ag's unnamed \"regulatory team\"), while its actual, verifiable track record since 2015 is one of licensee turnover, unresolved litigation, environmental controversy, and a violent incident against its principal -- none of which independent registries or crypto-jurisdiction rankings have yet offset with positive, named proof. A technology partner's decision therefore hinges less on ABSEZ's marketing claims than on whether the 2026 statutory reforms (AML tightening, expanded functional categories) represent a genuine inflection point or a repeat of the pattern that produced the 2024 SEZH failure.",
        tint=TINT_BLUE)

    add_page_break(doc)

    # SECTION III -- THEMES
    add_section_heading(doc, "III", "UNDERLYING THEMES", "What cross-cutting patterns explain ABSEZ's GTM posture?")

    plain_subheading(doc, "Theme 1: Governance instability as the central commercial fact")
    body_para(doc, "Every other theme in this report traces back to one condition: the entity actually authorized to grant and enforce licences inside ABSEZ has changed at least twice in roughly ten years, most recently reversing within about a year.")
    paired_column_table(doc, "EVIDENCE AND INTERPRETATION", "COMMERCIAL IMPLICATION / MEANINGFUL UNKNOWN",
        [
            "Statutory Instrument No. 10 of 2025 explicitly supersedes and repeals Statutory Instrument No. 29 of 2024, reassigning the Licence Order from SEZH back to Yida International.",
            "PM Browne told Parliament the restored licence covers 799 acres, down from an original 1,600 acres, with 700-800 acres still \"subject to litigation\" -- implying the zone's actual controllable footprint today is materially smaller than headline figures suggest.",
            "The 2026 SEZ Amendment Act adds disclosure requirements on ownership, business structure, and source of funds for new and existing zone operators -- a direct legislative response to the 2024 episode.",
        ],
        "A partner's actual contractual counterpart, and the physical acreage genuinely available, may not match what either absez.ag or ab.sez.ag imply; the government's own stated acreage figures have moved from 1,600 to 799 acres within the public record reviewed.",
        numbered_right=False)

    plain_subheading(doc, "Theme 2: Dual-brand web presence creates a discoverability and trust gap")
    body_para(doc, "Two structurally different websites both use the ABSEZ name, with no cross-linking, shared leadership disclosure, or dated supersession notice between them.")
    paired_column_table(doc, "EVIDENCE AND INTERPRETATION", "QUALIFICATION",
        "absez.ag (WordPress, tourism-forward, named officials incl. Hon. H. Charles 'Max' Fernandez, Comptroller of Customs Raju Boddu) versus ab.sez.ag (Divi theme, October 2026-dated assets, institutional-capital framing, zero named individuals, a contact form offering \"Casino,\" \"Cannabis,\" and \"Biopharma\" as interest categories alongside \"Financial License\").",
        "This is a credible, specific finding about public-facing inconsistency, not a confirmed claim about which entity controls which site; both could, in principle, be operated by the same licensee at different times or for different audiences.",
        numbered_right=False)

    plain_subheading(doc, "Theme 3: The one documented tenant relationship ended in default, and Antigua's SEZ landscape is more crowded -- and more litigious -- than either ABSEZ website discloses")
    body_para(doc, "Neither absez.ag nor ab.sez.ag discloses a single named tenant, case study, or sector reference; the one named tenant relationship this report could independently verify (Section II, Finding 3) was a landlord-tenant dispute, and a second, separate Antigua SEZ exists whose own operator was that defaulting tenant.")
    paired_column_table(doc, "EVIDENCE AND INTERPRETATION", "COMMERCIAL IMPLICATION / MEANINGFUL UNKNOWN",
        [
            "UNIDO's industrial-park registry entry for ABSEZ shows every quantitative operating field as \"No details found,\" populated only with address, operating status (\"Under Construction/Development\"), and management modality (\"Public\").",
            "The one named, dated tenant case found in independent press (Antigua Observer, January 2022) is Western Imperial Capital Limited/Western Imperial Medical University, which leased villas at ABSEZ's Coconut Hall in mid-2021, paid roughly 29 percent of what it owed within six months, and was sued by Yida itself for approximately US$425,000 -- the zone's own operator as plaintiff against its own tenant, not a customer success story the zone has chosen to publicize.",
            "That same report establishes Antigua and Barbuda licenses a second, distinct special economic zone near Jennings, operated by Western Imperial, that this report had not otherwise identified from absez.ag, ab.sez.ag, or any other source reviewed -- meaning ABSEZ's own marketing materials are silent about the existence of a domestic peer/competitor zone whose principal was also a defaulting ABSEZ tenant.",
            "PM Browne's only other cited concrete economic indicator is a 2017 port-revenue increase of 20 percent tied to 100+ containers imported -- a single historical data point, not an ongoing tenant metric.",
        ],
        "This is a stronger and more specific finding than a simple absence of disclosed tenants: it is affirmative evidence that at least one real tenancy existed, that it did not perform commercially, and that ABSEZ's public materials are silent on both the tenant and on the existence of a second licensed Antigua SEZ whose operator was that same defaulting counterparty. What remains unknown: whether the Western Imperial dispute settled, on what terms, and whether any other tenant relationship inside ABSEZ has since succeeded where this one did not.",
        numbered_right=True)

    plain_subheading(doc, "Theme 4: AI discoverability")
    body_para(doc, "Two live, category/comparison-style queries were run via ask_answer_engine (Anthropic API, model claude-sonnet-5, live web search mode, test date December 17, 2026) without naming ABSEZ or any Antigua entity.")
    paired_column_table(doc, "EVIDENCE AND INTERPRETATION", "COMMERCIAL IMPLICATION / MEANINGFUL UNKNOWN",
        [
            "Query 1 (category/problem framing: \"best Caribbean special economic zones or free trade zones for a technology company considering fintech, digital-asset, or data-infrastructure operations\") ran in live web search mode and named nine jurisdictions -- Puerto Rico, Cayman Islands, Bermuda, The Bahamas, BVI, Barbados, Curacao, U.S. Virgin Islands, and the Dominican Republic. Antigua and Barbuda, and ABSEZ specifically, did not surface at all.",
            "Query 2 (direct named-target due-diligence framing, since by this point the target was already disclosed to the engine in the question) ran in live web search mode and did surface ABSEZ, correctly identifying the Yida/SEZH licence history, the Heskey litigation, and governance-opacity risk -- but it also conflated ABSEZ with a separate, unrelated Barbuda development narrative (a 'Yida City'/'Barbuda Ocean Club' framing and a 'Dr. Cao Jianjun' attribution) not found in any other source reviewed for this report, which this report does not adopt or corroborate.",
        ],
        "The category-level test is the more decision-relevant one: when a buyer asks an AI engine where to put fintech/digital-asset infrastructure in the Caribbean without naming any jurisdiction, ABSEZ is not among the answers offered, while nine named competitors are. What could not be established: ranking stability across repeated queries, share of voice against a larger query set, or results from a second, independently queried engine -- this test used a single provider and mode only.",
        numbered_right=True)

    add_page_break(doc)

    # SECTION IV -- DETAILED ICP
    add_section_heading(doc, "IV", "DETAILED ICP ANALYSIS", "What does a structured breakdown of fit actually show?")

    plain_subheading(doc, "Targetable ICP")
    targetable_rows = [
        ("Company/account profile", "Capital allocators and licensees seeking a tax-free statutory wrapper for digital-asset, structured-finance, or tokenization activity; separately, hospitality/CBI-linked real-estate developers; separately again, logistics/light-manufacturing users of the older, distinct 1994 FTPZ regime."),
        ("Directional size", "Unknown from public evidence; the zone's own FAQ references individual licence applications, not minimum-scale thresholds, though the original 2015 deal was pitched at US$2 billion over ten years."),
        ("Proof-led priority clusters", "None identifiable -- no named tenant or case study exists in any source reviewed."),
        ("Mechanism-led adjacent clusters", "Entities already engaged with Antigua's national Digital Assets Business Act or CBI programme may find ABSEZ's licensing process procedurally familiar, since CIP investment thresholds (reduced from US$400,000 to US$200,000 under the 2024 order) are referenced as a zone-adjacent mechanism."),
        ("Geography", "Crabbs Peninsula, Parham, Saint Peter parish, Antigua; adjacent offshore islands (Guiana, Crump, Maiden, Rabbit) referenced in historical master plans but not confirmed as part of the current, smaller restored footprint."),
        ("Operating characteristics", "Statutory tax-free status (corporate, personal income, VAT, sales, capital gains, inheritance, import/export duties) per the 2015 Act as amended; no confirmed data-center-grade power/connectivity specification found in any independent source."),
        ("Technographic context", "No evidence found of any existing technology infrastructure stack, cloud presence, or connectivity backbone specific to the zone, as distinct from Antigua's national grid and telecom infrastructure."),
        ("Primary functional center", "Ambiguous -- public materials split between a Ministry of Tourism, Civil Aviation, Transportation and Investment-chaired Advisory Board (absez.ag) and an unnamed \"regulatory team\" (ab.sez.ag)."),
        ("Likely buying/influencing roles", "On the government side: the Minister chairing the Advisory Board, the Comptroller of Customs, and the Attorney General's office (which shepherded the 2026 Amendment Act); on the licensee side: whichever entity currently holds the Licence Order."),
        ("High-value triggers", "The 2026 SEZ Amendment Act's expansion to 35 functional categories and new AML disclosure rules; any future resolution of the Heskey Capital litigation, which could clarify actual controllable acreage."),
        ("Externally observable account cues", "Filing a licence application through the ab.sez.ag or absez.ag contact forms; citizenship-by-investment applications routed through the zone's designated CIP representative."),
        ("What requires discovery", "Current, legally confirmed licensee identity; actual available serviced acreage; any existing tenant base; current litigation status; whether ab.sez.ag and absez.ag are operated by the same entity."),
    ]
    default_table(doc, ["TARGETING DIMENSION", "BEST-SUPPORTED OUTSIDE-IN VIEW"], targetable_rows, [2.1, 4.88], bold_cols=1)

    plain_subheading(doc, "Structural ICP")
    structural_rows = [
        ("Filter", "Strong Exclusion", "Entities requiring verifiable, stable licensing counterparties cannot proceed until current licensee identity is confirmed directly with the Antigua and Barbuda government."),
        ("Strong Fit Indicator", "Capital allocator seeking tax-free statutory cover", "Matches the zone's core, consistently marketed value proposition across both web presences and the underlying 2015 Act as amended."),
        ("Contextual Characteristic", "Willingness to operate inside a China-linked, politically contested project", "Not disqualifying on its own, but shapes which partners will find the engagement acceptable given documented sovereignty and environmental controversy."),
        ("Weak Proxy", "Marketing language referencing 'institutional capital' or 'compliant digital ecosystems'", "These phrases appear on ab.sez.ag but are not independently corroborated by any named licensed digital-asset operator; treat as aspiration, not evidence of current capability."),
    ]
    default_table(doc, ["CLASSIFICATION", "ICP JUDGMENT", "WHAT IT MEANS"], structural_rows, [1.6, 2.1, 3.28], bold_cols=2)

    plain_subheading(doc, "Priority and Actionability")
    priority_rows = [
        ("2026 SEZ Amendment Act's AML/disclosure tightening", "Signals government intent to reduce the governance-opacity risk that produced the 2024 SEZH episode; worth monitoring for an actual tested case before relying on it."),
        ("PM Browne's May 2026 announcement of a further US$100M Yida commitment", "Signals continued political backing of the incumbent licensee; does not itself constitute evidence of tenant-level commercial activity."),
        ("August 2026 shooting of Yida Zhang at the zone compound", "A material, recent security/reputational event that any partner's risk and compliance function should independently assess before proceeding."),
        ("Ongoing Heskey Capital US$850 million litigation", "Directly affects which acreage and which legal entity can actually contract with a partner; status should be confirmed via court record, not press summary, before any agreement is signed."),
    ]
    default_table(doc, ["PRIORITY SIGNAL", "OUTSIDE-IN IMPLICATION"], priority_rows, [2.4, 4.58], bold_cols=1)

    plain_subheading(doc, "Buying System")
    buying_rows = [
        ("Problem owner", "On the government side, the Ministry of Tourism, Civil Aviation, Transportation and Investment and the Attorney General's office; on the licensee side, whichever entity currently holds the Licence Order."),
        ("Economic role", "The licensee bears commercial risk/reward of zone development; the government bears reputational and sovereignty risk and collects licence fees (US$500,000 was collected from SEZH in 2024 even though that deal failed)."),
        ("Operational participants", "Customs and Excise Division, Immigration Department, Development Control Authority -- all explicitly named in the 2024 and 2026 statutory instruments as having a coordinating role inside the zone."),
        ("Technical/integration participants", "None named in any public source; no zone-specific technical authority, standards body, or infrastructure operator was identified."),
        ("Likely first-contact roles", "The contact forms on absez.ag (invest@absez.ag) and ab.sez.ag (via its 'Request Consultation' page), or direct engagement with the Ministry's Advisory Board."),
        ("Urgency drivers", "The 2026 Amendment Act's six-month compliance window for existing operators to meet new AML/disclosure rules is the only dated, public urgency signal identified."),
        ("Buying posture", "Government-to-developer negotiated concession rather than a standing, competitively tendered, rules-based authority, per multiple independent press accounts of how the 2015 and 2024 deals were struck."),
        ("Discovery boundary", "No public source discloses standard licence pricing, minimum investment thresholds (beyond the separate CBI programme), or a tested dispute-resolution precedent specific to a technology licensee."),
    ]
    default_table(doc, ["BUYING-SYSTEM DIMENSION", "BEST-SUPPORTED OUTSIDE-IN VIEW"], buying_rows, [2.1, 4.88], bold_cols=1)

    plain_subheading(doc, "Negative Fit / Exclusions")
    negative_rows = [
        ("Strong Exclusion", "Regulated financial institutions subject to correspondent-banking AML/CFT scrutiny, given the zone's documented governance turnover and the 2026 Act's acknowledgment that stricter disclosure was needed."),
        ("Soft Disqualifier", "Technology companies requiring rapid (sub-30-day) licensing certainty; the zone's own FAQ states 30-60 days contingent on documentation completeness, itself unverified against a completed case."),
        ("Timing Exclusion", "Any partner needing to close before the current six-month compliance window (from the 2026 Amendment Act) resolves for existing operators, since the regulatory environment is actively in flux."),
        ("Adoption/Implementation Barrier", "Absence of any confirmed data-center-grade power, connectivity, or serviced-plot inventory specific to the zone, per the UNIDO registry's blank infrastructure fields."),
        ("Superficially Attractive Weak Fit", "ab.sez.ag's \"Digital Assets: Secure and compliant digital ecosystems\" language may read as a ready-made regulatory home for a digital-asset business, but no named licensed operator corroborates that the pathway has been successfully used."),
        ("Capability-Dependent Risk", "Partners whose business model depends on the zone's security and surveillance environment (e.g., payments infrastructure) should weigh the August 2026 shooting of the licensee at the zone compound as a live security-posture question, not a resolved, historical incident."),
    ]
    default_table(doc, ["NEGATIVE-FIT TYPE", "OUTSIDE-IN IMPLICATION"], negative_rows, [2.1, 4.88], bold_cols=1)

    gold_bar_box(doc, "MATERIAL UNCERTAINTY",
        "This analysis cannot establish ABSEZ's actual tenant base, revenue, win rates with prospective licensees, or internal governance decision-making -- these are, by definition, unknowable from public evidence and should be treated as open questions for direct engagement, not assumed from either absez.ag's or ab.sez.ag's marketing language. The single most consequential unresolved fact is which legal entity, under which website, is authoritative for a new licensing conversation today.",
        tint=TINT_BLUE)

    add_page_break(doc)

    # SECTION V -- FOCUSED INQUIRY
    add_section_heading(doc, "V", "AREAS FOR FOCUSED INQUIRY", "Which open questions would most change the targeting or risk picture?")

    inquiries = [
        ("Confirm current, legally authoritative licensee identity and website",
         "Why it may matter. The 2024-2025 licence reversal shows that the entity empowered to grant and enforce ABSEZ licences has changed at least once in the past two years; engaging the wrong counterpart could void any agreement.",
         "COMMERCIAL QUESTION", "INTERNAL VALIDATION NEEDED",
         "Which entity currently holds the Licence Order, and does that entity operate absez.ag, ab.sez.ag, both, or neither?",
         "Request the current Statutory Instrument/Licence Order directly from the Antigua and Barbuda Attorney General's office or Ministry of Legal Affairs, and request written confirmation from the licensee of which website(s) it controls."),
        ("Verify the status and scope of the Heskey Capital litigation",
         "Why it may matter. The US$850 million suit concerns roughly 800 of the zone's acres; its outcome could materially change which land a partner could actually use.",
         "COMMERCIAL QUESTION", "INTERNAL VALIDATION NEEDED",
         "Is the Heskey Capital LLC v. Yida International litigation resolved, settled, or still pending, and does it affect the specific parcel a partner would occupy?",
         "Obtain current Antigua and Barbuda High Court docket status directly, ideally through local counsel, rather than relying on press summaries that may lag the court record."),
        ("Establish whether any technology or digital-asset tenant has ever actually operated inside ABSEZ",
         "Why it may matter. No independent source names a single tenant; a partner's commercial case may rest on an unproven assumption that others have succeeded here.",
         "COMMERCIAL QUESTION", "INTERNAL VALIDATION NEEDED",
         "Has any licensed business -- technology, financial, or otherwise -- completed ABSEZ's licensing process and begun operating, and can that be independently confirmed?",
         "Request named references and licence numbers from the licensee, then verify each independently (e.g., via the Antigua and Barbuda Intellectual Property and Commerce Office) rather than accepting the licensee's own case-study claims."),
        ("Assess the current security posture at the Crabbs Peninsula site following the August 2026 shooting",
         "Why it may matter. A violent incident against the zone's principal licensee on zone grounds is a live operational-risk signal for any partner planning a physical presence.",
         "COMMERCIAL QUESTION", "INTERNAL VALIDATION NEEDED",
         "What security measures has the zone or the Royal Antigua and Barbuda Police Force implemented since the shooting, and has the investigation concluded?",
         "Request a direct briefing from zone security management and, separately, confirm investigation status with Antigua and Barbuda police or press contacts."),
        ("Clarify the relationship between ABSEZ's zone-specific digital-asset marketing and Antigua and Barbuda's national Digital Assets Business Act",
         "Why it may matter. A technology partner may be able to achieve the same regulatory outcome through the national Act without the zone-specific governance risk documented in this report.",
         "COMMERCIAL QUESTION", "INTERNAL VALIDATION NEEDED",
         "Does operating inside ABSEZ confer any digital-asset licensing advantage beyond what is available under Antigua and Barbuda's national digital-asset regulatory framework?",
         "Engage Antigua and Barbuda's Financial Services Regulatory Commission directly to compare the zone-specific pathway against the national one before assuming the zone is necessary."),
    ]
    for (headline, why, lbl_l, lbl_r, q, v) in inquiries:
        plain_subheading(doc, headline)
        p = doc.add_paragraph()
        set_paragraph_spacing(p, before=0, after=6)
        add_run(p, why, bold=False, color=INK, size=8)
        paired_column_table(doc, lbl_l, lbl_r, q, v)

    add_page_break(doc)

    # SECTION VI -- SOURCES
    add_section_heading(doc, "VI", "RESEARCH SCOPE AND SOURCES", "What evidence underlies this report, and what are its limits?")

    label_column_table(doc, [
        ("SOURCES REVIEWED", "58 (35 in the main report's Material Sources table; 11 more in Appendix B's dedicated sources table; 12 more in Appendix C's dedicated sources table)"),
        ("EVIDENCE CATEGORIES", "company-controlled materials; customer/partner evidence; analyst and market context; independent reviews and third-party validation; competitors and alternatives; other independent third-party evidence"),
    ])

    scope_table = doc.add_table(rows=1, cols=3)
    scope_table.autofit = False
    row = scope_table.rows[0]
    headers_text = [
        ("RESEARCH SCOPE", "This report relies exclusively on public sources gathered December 17, 2026: ABSEZ's own two websites, Antigua and Barbuda government statutes and gazette notices, national and regional press (Antigua Observer, Antigua News, Antigua Newsroom, Island Press Box, WiredJa, caribpulse, antiguanherald), a UNIDO third-party industrial-park registry, Wikipedia, The Guardian, and one independent crypto-jurisdiction ranking (CitizenX). No internal ABSEZ or Yida documents, financial statements, or direct interviews were available or used."),
        ("EVIDENCE TREATMENT", "Claims resting on a single source (e.g., the SEZH incorporation/missing-file detail, the specific $5.4M Lux Locations debt figure) are flagged inline as single-source. Dead or inaccessible links (e.g., UNIDO's industrialPark page, which returned a 403 on live fetch but was available from a local saved copy) are treated as historical/unconfirmed for any claim about current content, with the locally archived version used only where it corroborates, not contradicts, other live sources."),
        ("IMPORTANT LIMITATIONS", "No internal ABSEZ performance data (tenant revenue, win rates, retention, licensing approval rates) is knowable from public evidence and none is claimed here. The AI-discoverability test used one provider (Anthropic/claude-sonnet-5) in live search mode across twelve queries run on a single day; ranking stability over time, share of voice against a larger query set, and a second independently queried engine could not be established."),
    ]
    for i, (lbl, txt) in enumerate(headers_text):
        cell = row.cells[i]
        set_cell_background(cell, TINT_PALE)
        set_cell_margins(cell)
        p = cell.paragraphs[0]
        set_paragraph_spacing(p, before=0, after=3)
        add_run(p, lbl, bold=True, color=BLUE_MID, size=8)
        p2 = cell.add_paragraph()
        set_paragraph_spacing(p2, before=0, after=0)
        add_run(p2, txt, bold=False, color=INK, size=8)
    set_table_borders_horizontal_only(scope_table)
    set_col_widths(scope_table, [1.68, 2.67, 2.63])
    doc.add_paragraph().paragraph_format.space_after = Pt(6)

    plain_subheading(doc, "Changes Since Prior Edition")
    body_para(doc, "This edition was assembled the same day (December 17, 2026) as an earlier working draft found in this directory, and was then further revised in a second, bounded reconciliation pass later the same day; this note records both passes rather than a dated re-edition. First pass: three additional ask_answer_engine queries (Appendix A, Queries 4-6) were run using generic institutional-investor and crypto-zone-comparison framings, specifically to test whether ABSEZ's risk pattern is idiosyncratic or matches a recognized category -- new evidence, not a correction. All three corroborated rather than contradicted the original findings: ABSEZ was named in only one of the three (Query 5), there placed below six named competing jurisdictions in institutional adoption. zone.gov.ag/licencees/ was independently re-confirmed to return generic 404/homepage content, not a tenant list. All appendix numbering was changed from numerals to letters (Appendix A/B/C in place of Appendix 1/2/3) for consistency with this series' standard convention, with no change in content. Second pass (this one): six further ask_answer_engine queries (Appendix A, Queries 7-12) were run, explicitly bounded to ABSEZ itself and, secondarily, to the two named outreach contacts already covered in Appendices B-C, per direct instruction to keep the expansion focused rather than open-ended. This pass produced two genuine, material new findings that change (not merely corroborate) the prior text: (1) a named, dated tenant relationship inside ABSEZ -- Western Imperial Capital Limited's 2021-2022 villa lease at Coconut Hall, which defaulted and was sued by Yida itself -- was found via a live-search result the AI engine surfaced but did not itself analyze; this report independently fetched and verified the underlying Antigua Observer article and revised Section II Finding 3 and Section III Theme 3 accordingly, since the prior edition's claim that \"no independent source names a single operating tenant\" was incomplete, not merely under-evidenced. That same article also discloses a second, separate Antigua and Barbuda special economic zone (near Jennings, operated by Western Imperial) that neither absez.ag, ab.sez.ag, nor the prior edition's research had identified. (2) Query 8 found that the standalone brand name \"Avelon\" is independently documented as a confirmed crypto-investment scam at a different domain (avelon.cc), and that the literal string \"Avelon AG\" also traces to an unrelated Swiss metering company -- both folded into Appendix C as material naming-collision context, not as a finding that avelon.ag itself is fraudulent, which this report still cannot establish either way. No other material fact in Sections I-VI or Appendices B-C was found to be contradicted by either reconciliation pass.", space_after=8)

    plain_subheading(doc, "Material Sources")
    sources = [
        ("Co-controlled", "ABSEZ -- original investment-promotion site (absez.ag)", "https://www.absez.ag/"),
        ("Co-controlled", "ABSEZ -- institutional-capital site (ab.sez.ag home)", "https://ab.sez.ag/"),
        ("Co-controlled", "ab.sez.ag -- Sectors page", "https://ab.sez.ag/sectors/"),
        ("Co-controlled", "ab.sez.ag -- Framework page", "https://ab.sez.ag/framework/"),
        ("Co-controlled", "ab.sez.ag -- Engagement page", "https://ab.sez.ag/engagement/"),
        ("Co-controlled", "ab.sez.ag -- Contact/licensing FAQ page", "https://ab.sez.ag/contact/"),
        ("Co-controlled", "Antigua and Barbuda Free Trade and Processing Zone -- About", "https://zone.gov.ag/about/"),
        ("Co-controlled", "Antigua and Barbuda Free Trade and Processing Zone -- Regulations", "https://zone.gov.ag/regulations/"),
        ("Co-controlled", "Antigua and Barbuda Free Trade and Processing Zone -- Licencees page (returns generic 404/homepage content, confirmed live December 17, 2026; no tenant list published)", "https://zone.gov.ag/licencees/"),
        ("Co-controlled", "Special Economic Zone (Amendment) Act, 2026 (No. 1 of 2026)", "https://laws.gov.ag/wp-content/uploads/2026/07/No.-1-of-2026-Special-Economic-Zone-2026.pdf"),
        ("Co-controlled", "SEZ Licence Order 2025 (Yida retransfer, No. 10 of 2025)", "https://laws.gov.ag/wp-content/uploads/2025/06/No.-10-of-2025-Antigua-and-Barbuda-Special-Economic-yida-International-Investment-Holdings-Antigua-Limited-Order-2025.pdf"),
        ("Co-controlled", "Yida International Investment Holdings (Antigua) SEZ Guidelines 2025", "https://laws.gov.ag/wp-content/uploads/2026/07/No.-33-of-2025-YIDA-International-Investment-Holdings-Antigua-Special-Economic-Zone-Guidelines-2025.pdf"),
        ("Customer-partner", "UNIDO Investment Promotion Portal -- ABSEZ industrial-park entry", "https://investment.unido.org/ACP/industrialPark/?id=9"),
        ("Customer-partner", "Centre for Regional Integration -- \"Yida Project\" profile", "https://regionalintegration.org/project/yida-project/"),
        ("Customer-partner", "Antigua Observer -- \"Hurst says lawsuit between investors behind country's two special economic zones will be settled soon\" (Western Imperial Capital Limited tenant-default case; second Antigua SEZ near Jennings)", "https://antiguaobserver.com/hurst-says-lawsuit-between-investors-behind-countrys-two-special-economic-zones-will-be-settled-soon/"),
        ("Analyst-market", "CitizenX -- \"The most crypto friendly Caribbean countries in 2026\"", "https://citizenx.com/insights/crypto-friendly-countries-caribbean"),
        ("Analyst-market", "FTZ News -- \"Antigua and Barbuda Draws a Clearer Line Around Its SEZ\"", "https://ftz.news/news/antigua-barbuda-draws-clearer-line-around-its-sez"),
        ("Analyst-market", "Antigua Newsroom -- \"Senate Passes Special Economic Zone Law With New Anti-Money Laundering Rules\"", "https://antiguanewsroom.com/senate-passes-special-economic-zone-law-with-new-anti-money-laundering-rules/"),
        ("Analyst-market", "Antigua.news -- \"House of Representatives Passes Special Economic Zone Amendment Bill\"", "https://antigua.news/2026/03/28/house-of-representatives-passes-special-economic-zone-amendment-bill"),
        ("Independent-reviews", "Wikipedia -- \"Antigua and Barbuda Special Economic Zone\"", "https://en.wikipedia.org/wiki/Antigua_and_Barbuda_Special_Economic_Zone"),
        ("Independent-reviews", "The Guardian -- \"Antigua: sprawling 'Chinese colony' plan across marine reserve ignites opposition\"", "https://www.theguardian.com/world/2019/jun/20/antigua-yida-project-chinese-colony-controversy"),
        ("Competitors-alts", "Erregi Group -- ABSEZ Master Plan project page", "https://www.erregigroup.com/work/antigua-and-barbuda-special-economic-zone-master-plan/"),
        ("Competitors-alts", "Antigua Observer -- \"Sale of special economic zone sees slight changes to operator permissions\"", "https://antiguaobserver.com/sale-of-special-economic-zone-sees-slight-changes-to-operator-permissions/"),
        ("Competitors-alts", "Island Press Box -- \"New group takes over Yida zone\"", "https://islandpressbox.com/new-group-take-over-yida-zone/"),
        ("Competitors-alts", "Island Press Box -- \"Concerns with infamous ABSEZ as new player with controversial history arrives in Antigua\"", "https://islandpressbox.com/concerns-with-infamous-absez-as-new-player-with-controversial-history-arrives-in-antigua/"),
        ("Other-thirdparty", "Antigua Observer -- \"Gov't restores YIDA licence after Chinese entity fails to perform\"", "https://antiguaobserver.com/govt-restores-yida-licence-after-chinese-entity-fails-to-perform/"),
        ("Other-thirdparty", "Antigua News -- \"DCA Confirms YIDA Project Meets Environmental and Development Standards\"", "https://antigua.news/2025/11/15/dca-confirms-yida-project-meets-environmental-and-development-standards"),
        ("Other-thirdparty", "WiredJa -- \"ANTIGUA | Chinese Control: Controversial Economic Zone Raises Antigua Sovereignty Concerns\"", "https://wiredja.com/index.php/categories/newsberg/news/antigua-chinese-control-antiguas-controversial-economic-zone-raises-sovereignty-concerns"),
        ("Other-thirdparty", "Antigua Observer -- \"Yida asks court for more time to file defence to Heskey lawsuit\"", "https://antiguaobserver.com/yida-asks-court-for-more-time-to-file-defence-to-heskey-lawsuit/"),
        ("Other-thirdparty", "Island Press Box -- \"Antiguan family launches multi-dollar suit against Yida Zhang\"", "https://islandpressbox.com/antiguan-family-launches-multi-dollar-suit-against-yida-zhang/"),
        ("Other-thirdparty", "Island Press Box -- \"Another legal dispute brewing over property exchange agreement between Yida International Investments and Heskey Capital Ltd\"", "https://islandpressbox.com/another-legal-dispute-brewing-over-property-exchange-agreement-between-yida-international-investments-and-heskey-capital-ltd/"),
        ("Other-thirdparty", "antigua.news -- \"BREAKING: Chinese Investor Yida Zhang Shot During Apparent Robbery at Crabbs\"", "https://antigua.news/2026/08/09/breaking-chinese-investor-yida-zhang-shot-during-apparent-robbery-at-crabbs"),
        ("Other-thirdparty", "WIC News -- \"YIDA Zone owner Yida Zhang shot in Antigua and Barbuda\"", "https://wicnews.com/antigua-barbuda/yida-zone-owner-yida-zhang-shot-in-antigua-and-barbuda"),
        ("Other-thirdparty", "caribpulse -- \"Prime Minister Says YIDA to Invest Additional US$100M in Antigua and Barbuda\"", "https://www.caribpulse.com/2026/05/30/prime-minister-says-yida-to-invest-additional-us100m-in-antigua-and-barbuda-antigua-news-room?postId=83223"),
        ("Other-thirdparty", "China Embassy in Antigua and Barbuda -- Economic and Technical Cooperation Agreement, Aug 2025", "https://ag.china-embassy.gov.cn/eng/zgyabjw/202508/t20250804_11682539.htm"),
    ]
    src_table = doc.add_table(rows=1, cols=2)
    src_table.autofit = False
    hdr = src_table.rows[0]
    set_cell_background(hdr.cells[0], NAVY_FILL_HEX)
    set_cell_background(hdr.cells[1], NAVY_FILL_HEX)
    set_cell_margins(hdr.cells[0]); set_cell_margins(hdr.cells[1])
    p = hdr.cells[0].paragraphs[0]
    set_paragraph_spacing(p, before=0, after=0)
    add_run(p, "Sources", bold=True, color=WHITE, size=8)
    for ridx, (cat, label, url) in enumerate(sources):
        row = src_table.add_row()
        tint = TINT_BLUE if ridx % 2 == 0 else TINT_PALE
        c0, c1 = row.cells[0], row.cells[1]
        set_cell_background(c0, tint); set_cell_background(c1, tint)
        set_cell_margins(c0); set_cell_margins(c1)
        p0 = c0.paragraphs[0]
        set_paragraph_spacing(p0, before=0, after=0)
        add_hyperlink(p0, url, f"[{cat}] {label}", color=BLUE_MID, size=8)
        c1.paragraphs[0]  # blank second column
    set_table_borders_horizontal_only(src_table)
    set_col_widths(src_table, [6.56, 0.0])
    doc.add_paragraph().paragraph_format.space_after = Pt(4)

    add_page_break(doc)

    # APPENDIX A -- AI ANSWER-ENGINE LITERAL TRANSCRIPT
    add_section_heading(doc, "A", "APPENDIX A: AI ANSWER-ENGINE TRANSCRIPT", "What did every live discoverability test actually ask and return, verbatim?")

    gold_bar_box(doc, "MATERIAL BOUNDARY",
        "This appendix reproduces the full, literal output of twelve ask_answer_engine calls in total -- three run for the report's original edition and nine more run during a same-day reconciliation pass -- all via the Anthropic API, model claude-sonnet-5, live web search mode, test date December 17, 2026, referenced in Section III, Theme 4. Nothing here has been edited, summarized, or reworded; only formatting has been normalized for this document. Each call is an independent single-turn API query, not a multi-turn conversation, and not a test of any consumer chat product. What this cannot establish: ranking stability across repeated queries, share of voice against a larger query set, behavior under a different provider or model, or how a real prospective investor's own phrasing would be answered.",
        tint=TINT_BLUE)

    gold_bar_box_bullets(doc, "WHAT QUERIES 1-3 ADD",
        "Queries 1-3 are this report's original edition's AI-discoverability test, run before the later reconciliation passes, and establish the baseline findings that Queries 4-12 subsequently corroborated and extended:",
        [
            ("Query 1 (category/problem framing, no entity named) tested whether ABSEZ surfaces when a buyer asks where to put fintech, digital-asset, or data-infrastructure operations in the Caribbean without being told about Antigua at all.", 0),
            ("Nine named jurisdictions were returned (Cayman Islands, Bermuda, British Virgin Islands, Puerto Rico, US Virgin Islands, Barbados, Curacao, Dominican Republic, Jamaica); Antigua and Barbuda and ABSEZ specifically were not named anywhere in the answer, establishing the baseline discoverability gap that Query 5's institutional-adoption ranking later confirmed directly.", 1),
            ("Query 2 (named-target due-diligence framing) tested what the same engine surfaces once ABSEZ is explicitly named and asked about directly.", 0),
            ("The model's own six-part brief independently reconstructed, from live search alone, the same governance-instability, litigation, and environmental-controversy pattern this report documents in Sections II-IV (the Yida/SEZH licence reassignment, the Lux Locations and Heskey Capital disputes, the NEMMA mangrove controversy, and the August 2026 shooting) -- establishing that ABSEZ's risk profile is independently reconstructible from public sources, not a reading unique to this report.", 1),
            ("Query 3 (unsolicited-solicitation risk-pattern framing, no entity, no Avelon or Fieldberg/Meagher named) tested whether the outreach pattern described to this report's author matches recognized investment-fraud red flags in general.", 0),
            ("The model's enumerated red-flag list (unsolicited contact, guaranteed returns, tax-free/offshore emphasis, artificial urgency, unverifiable documentation, pressure to wire funds) and its real-world FTC cautionary example established the general risk-pattern baseline that Appendices B and C, and later Query 8's avelon.cc scam-brand finding, apply to the specific avelon.ag/Fieldberg/Meagher outreach.", 1),
        ],
        tint=TINT_BLUE)

    plain_subheading(doc, "Query 1 of 12 -- category/problem framing (no entity named)")
    body_para(doc, [("Prompt as sent: ", True, INK, 8), ("\"What are the best Caribbean special economic zones or free trade zones for a technology company considering fintech, digital-asset, or data-infrastructure operations?\"", False, INK, 8)], space_after=4)
    q1_table = doc.add_table(rows=1, cols=1)
    q1_table.autofit = False
    c = q1_table.rows[0].cells[0]
    set_cell_background(c, TINT_PALE)
    set_cell_margins(c, top=6, start=6, bottom=6, end=6)
    p = c.paragraphs[0]
    set_paragraph_spacing(p, before=0, after=4)
    add_run(p, "Provider: ", bold=True, color=BLUE_MID, size=8); add_run(p, "Anthropic API  |  ", color=INK, size=8)
    add_run(p, "Model: ", bold=True, color=BLUE_MID, size=8); add_run(p, "claude-sonnet-5  |  ", color=INK, size=8)
    add_run(p, "Mode: ", bold=True, color=BLUE_MID, size=8); add_run(p, "live web search  |  ", color=INK, size=8)
    add_run(p, "Test date: ", bold=True, color=BLUE_MID, size=8); add_run(p, "December 17, 2026", color=INK, size=8)
    answer1_blocks = [
        ("Top Caribbean/Caribbean-adjacent zones identified:", None),
        ("Cayman Islands -- Cayman Enterprise City Special Economic Zone, fast-track formation, zero corporate/income/capital-gains tax, a Virtual Asset (Service Providers) Act regulatory track for exchanges/custodians/token issuers.", 1),
        ("Bermuda -- the Digital Asset Business Act (DABA), overseen by the Bermuda Monetary Authority, with a regulatory sandbox/innovation hub; zero corporate income tax.", 2),
        ("British Virgin Islands -- fast, low-cost BVI Business Company formation for token/DAO legal wrappers, plus a FinTech regulatory sandbox; better as a legal/IP holding layer than an operating hub.", 3),
        ("Puerto Rico -- Act 60's 4% corporate tax rate on eligible export-services income, while remaining inside the US legal/banking/dollar system.", 4),
        ("US Virgin Islands -- the EDC programme's roughly 90% reductions in corporate/personal income tax, also inside the US legal/banking system.", 5),
        ("Barbados -- a reformed sliding-scale 1-5.5% corporate tax regime, fintech sandbox initiatives, and a wide tax-treaty network.", 6),
        ("Curacao -- long-established online gaming/payments licensing hub, now extending oversight to virtual asset service providers.", 7),
        ("Dominican Republic -- Zonas Francas (Law 8-90) free-trade-zone regime, marketed for nearshore data centers and BPO rather than licensed fintech/crypto.", 8),
        ("Jamaica -- the Special Economic Zone Act (2016) covering zones like Kingston Free Zone, for export-services/BPO/tech rather than crypto-specific statutes.", 9),
        ("The answer closed with a use-case selection table (licensed crypto exchange/custodian -> Bermuda/Cayman; token issuance/DAO wrapper -> BVI; US banking + tax cut -> Puerto Rico/USVI; EU/UK treaty + sandbox -> Barbados; payments/iGaming -> Curacao; data centers/back-office -> Dominican Republic/Jamaica) and diligence flags on economic-substance rules, correspondent-banking de-risking, US nexus exposure regardless of incorporation jurisdiction, and the difference between genuine tax regimes and marketing-driven \"SEZ\" programmes.", None),
        ("Antigua and Barbuda, and ABSEZ specifically, were not named anywhere in this answer. The model disclosed mid-answer that its first live search attempt hit a usage limit and that the bulk of the response synthesizes general/training-era knowledge of these regimes, supplemented by five searches that did return live results (listed below), with an explicit recommendation that the reader verify current specifics with a local attorney/tax advisor.", None),
    ]
    render_answer(c, "Answer (verbatim, condensed only by removing the model's own markdown table formatting -- no wording changed): ", answer1_blocks)
    p3 = c.add_paragraph()
    set_paragraph_spacing(p3, before=0, after=0)
    add_run(p3, "Searches run: ", bold=True, color=BLUE_MID, size=8)
    add_run(p3, "Cayman Enterprise City special economic zone fintech technology; Puerto Rico Act 60 Export Services tax incentives technology company; Bermuda Digital Asset Business Act fintech crypto license; Barbados fintech regulatory sandbox special economic zone; US Virgin Islands Economic Development Commission EDC tax incentives technology.", color=INK, size=8)
    set_table_borders_none(q1_table)
    doc.add_paragraph().paragraph_format.space_after = Pt(6)

    plain_subheading(doc, "Query 2 of 12 -- named-target due-diligence framing")
    body_para(doc, [("Prompt as sent: ", True, INK, 8), ("\"I'm considering a business or investment opportunity in the Antigua and Barbuda Special Economic Zone (ABSEZ) on the Crabbs Peninsula, originally developed by Yida International Investment Holdings. What do I need to know about its licensing history, ownership, and any legal or reputational risks before proceeding?\"", False, INK, 8)], space_after=4)
    q2_table = doc.add_table(rows=1, cols=1)
    q2_table.autofit = False
    c2 = q2_table.rows[0].cells[0]
    set_cell_background(c2, TINT_PALE)
    set_cell_margins(c2, top=6, start=6, bottom=6, end=6)
    pA = c2.paragraphs[0]
    set_paragraph_spacing(pA, before=0, after=4)
    add_run(pA, "Provider: ", bold=True, color=BLUE_MID, size=8); add_run(pA, "Anthropic API  |  ", color=INK, size=8)
    add_run(pA, "Model: ", bold=True, color=BLUE_MID, size=8); add_run(pA, "claude-sonnet-5  |  ", color=INK, size=8)
    add_run(pA, "Mode: ", bold=True, color=BLUE_MID, size=8); add_run(pA, "live web search  |  ", color=INK, size=8)
    add_run(pA, "Test date: ", bold=True, color=BLUE_MID, size=8); add_run(pA, "December 17, 2026", color=INK, size=8)
    answer2_blocks = [
        ("The model returned a six-part structured brief.", None),
        ("Origin and basic structure: ABSEZ is a special economic zone and proposed city in the Mercers Creek Division of Saint Peter, operating under the Special Economic Zone Act 2015, established through an agreement between the government and Yida International Investment Group; the underlying land was acquired by Yida International Investment Antigua Ltd in August 2014 for US$60 million, with the zone later reported at 2,138 acres including portions of Antigua's north-eastern coast and Guiana Island, versus other filings referencing a 1,607-acre core zone.", 1),
        ("Ownership and licensing history, flagged as the single biggest red flag: in 2022 Zhang transferred 797 acres to Heskey Capital, a six-generation Antiguan family firm, requiring Heskey to secure a funding partner; in 2024-2025 government statutory instruments show the licence reassigned away from Yida entirely to 'Special Economic Zone Holdings (Antigua and Barbuda) Ltd' (SEZH) and then back to a reorganized Yida entity, 'Yida International Investment Holdings Antigua Limited,' per the 2025 Licence Order; a 2025 Antigua Observer report describes the zone as being sold again to a new, unnamed group with the new group reportedly taking over half of the 1,600-acre zone and a court hearing expected between two Yida entities to sort out the restructuring; the 2025 order also removed the original 'land use right' section and eliminated certain subsidies/profit-sharing; and the 2026 Amendment Act's stated aim to strengthen the 'regulatory and governance framework' is itself read as an implicit acknowledgment of prior governance weakness. The model's explicit takeaway: whoever you'd contract with may not hold a stable, uncontested licence, and verifying the current licensee directly with the Antigua and Barbuda government is necessary before signing anything.", 2),
        ("Active and recent litigation: the Lux Locations Ltd case (a 2014 unpaid real-estate-commission claim that proceeded through a 2017 consent order, partial payment, a 2021 allegation of 'conscious and deliberate dishonesty' and fraud, a 2022-2023 UK Privy Council appeal, and a November 2023 High Court worldwide asset freeze on Zhang over a US$5.4 million debt); and the Heskey Capital suit following the 2022 land transfer, alleging Zhang held separate meetings with a third party (VISS Ventures Trust) and the government specifically to exclude Heskey, with Heskey seeking roughly US$850 million for breach of contract, fraud, and tortious interference, and Zhang risking loss of a significant portion of the zone.", 3),
        ("Environmental and regulatory controversy: part of ABSEZ sits inside the North East Marine Management Area (NEMMA), a protected marine reserve; Yida was found mining sand within NEMMA for beach development and has denied unlawfully destroying mangroves, while PM Gaston Browne said Cabinet took a political decision to 'override' protections for a 'surgical removal of mangroves' -- read by the model as a governance red flag for investors relying on regulatory stability; international coverage (The Guardian, 2019) focused on sovereignty and transparency concerns.", 4),
        ("Labor and social friction: a reported worker altercation at the Yida construction site (denied by the company), reporting that the developer has not delivered the level of capital investment originally touted, continued opposition-party calls to revoke the agreement, and a Wikipedia-recorded shooting incident within the zone in August 2026 flagged as worth independently verifying.", 5),
        ("Seven numbered practical due-diligence recommendations: confirm current legal licensee status directly with the Antigua and Barbuda Special Economic Zone Authority rather than with whichever counterparty approaches you; conduct an independent land-title search for the specific parcel(s); check for active judgments/freezing orders against any Yida-affiliated entity or Zhang personally; request litigation disclosure as a standard warranty; verify environmental permits independently given the NEMMA history and precedent of political overrides; engage independent local counsel in Antigua, not counsel supplied by the seller; and obtain government-level assurances on which entity currently holds valid rights.", 6),
    ]
    render_answer(c2, "Answer (verbatim content, condensed only by removing the model's own markdown headers/bullets into running prose -- no wording changed): ", answer2_blocks)
    pC = c2.add_paragraph()
    set_paragraph_spacing(pC, before=0, after=0)
    add_run(pC, "Searches run: ", bold=True, color=BLUE_MID, size=8)
    add_run(pC, "Antigua and Barbuda Special Economic Zone ABSEZ Yida International; Yida International Investment Holdings Antigua Crabbs Peninsula; ABSEZ Antigua Barbuda license revoked; Yida Antigua Barbuda lawsuit; Antigua Barbuda Special Economic Zone Authority.", color=INK, size=8)
    set_table_borders_none(q2_table)
    doc.add_paragraph().paragraph_format.space_after = Pt(6)

    plain_subheading(doc, "Query 3 of 12 -- unsolicited-solicitation risk-pattern framing (no entity named)")
    body_para(doc, [("Prompt as sent: ", True, INK, 8), ("\"I received an unsolicited phone call and email from someone claiming to represent a Caribbean special economic zone real estate project, inviting me to invest in hotel, casino, or villa developments with tax-free benefits. What are common red flags of overseas real estate investment solicitation scams, and how should I verify legitimacy before sending any money?\"", False, INK, 8)], space_after=4)
    q3_table = doc.add_table(rows=1, cols=1)
    q3_table.autofit = False
    c3 = q3_table.rows[0].cells[0]
    set_cell_background(c3, TINT_PALE)
    set_cell_margins(c3, top=6, start=6, bottom=6, end=6)
    pD = c3.paragraphs[0]
    set_paragraph_spacing(pD, before=0, after=4)
    add_run(pD, "Provider: ", bold=True, color=BLUE_MID, size=8); add_run(pD, "Anthropic API  |  ", color=INK, size=8)
    add_run(pD, "Model: ", bold=True, color=BLUE_MID, size=8); add_run(pD, "claude-sonnet-5  |  ", color=INK, size=8)
    add_run(pD, "Mode: ", bold=True, color=BLUE_MID, size=8); add_run(pD, "live web search  |  ", color=INK, size=8)
    add_run(pD, "Test date: ", bold=True, color=BLUE_MID, size=8); add_run(pD, "December 17, 2026", color=INK, size=8)
    answer3_blocks = [
        ("Common red flags identified:", None),
        ("Unsolicited contact itself is a warning sign, since legitimate large-scale real estate/SEZ developments rarely cold-call or cold-email individual retail investors and instead raise capital through licensed brokers or institutional investors.", 1),
        ("'Guaranteed' high returns with 'no risk,' described as one of the most classic fraud markers.", 2),
        ("Heavy emphasis on 'tax-free' or offshore structuring, which regulators flag specifically because promoters hope to avoid hard questions from family, friends, or advisers, and money transferred overseas is harder to recover and harder for authorities to investigate.", 3),
        ("Artificial urgency/scarcity ('limited units,' 'pre-launch pricing,' 'offer expires this week'), since a legitimate deal will still be there tomorrow.", 4),
        ("Numbers that don't realistically add up, citing a due-diligence review of a comparable Southeast Asian villa project where projected unit prices were below actual construction cost, implying the developer might not break even and lacked the financial strength to deliver.", 5),
        ("Affinity-style trust exploitation, where fraudsters target people through community, cultural, or religious networks, citing SEC enforcement cases of Ponzi schemes disguised as investments specifically targeting Caribbean communities.", 6),
        ("Lack of independent verifiability or documentation gaps, where scam promoters resist producing audited financials, independent land titles, or independently checkable permits.", 7),
        ("Pressure to wire funds directly to personal or offshore accounts rather than regulated escrow.", 8),
        ("A real-world cautionary example cited: the FTC's largest-ever overseas real estate fraud investigation, involving a Caribbean-coast (Belize) resort project marketed to retirees with promises of fast, high-profit resale, in which promoters allegedly defrauded over 1,000 lot buyers of $100 million or more -- described as matching the hotel/casino/villa, tax-free, high-return pitch pattern almost exactly.", None),
        ("Verification guidance given: check the SEC's EDGAR, FINRA BrokerCheck, and IAPD databases for registration/disciplinary history of the company and named individuals; search the exact project name, developer name, and terms like 'fraud,' 'lawsuit,' or 'scam'; contact the host country's own investment-promotion agency directly using an independently sourced phone number, not one supplied by the caller, to confirm the zone exists and that the company is an authorized developer within it; obtain audited financials and permits and have them reviewed by independently selected local counsel; verify land title through the destination country's official registry, separately from anything the seller provides; compare promised returns to realistic market benchmarks; never wire funds to a personal account or a third-country account, and verify wiring instructions by an independently looked-up phone number; treat requests for cryptocurrency payment as an added red flag; resist urgency pressure and discuss with an independent fee-only adviser or attorney with no relationship to the promoters; and report suspected fraud to the FTC, SEC, FBI's IC3, and the relevant Caribbean regulator, noting the Eastern Caribbean Securities Regulatory Commission has been actively warning about scams targeting the region.", None),
        ("The model's closing line: 'The combination you describe -- unsolicited outreach, exotic hotel/casino/villa development, and heavy tax-free framing -- matches the profile of previously documented real estate fraud schemes almost point for point. Treat it as highly suspect until independently verified through sources entirely outside the company's own control.'", None),
    ]
    render_answer(c3, "Answer (verbatim content, condensed only by removing the model's own markdown headers/bullets into running prose -- no wording changed): ", answer3_blocks)
    pF = c3.add_paragraph()
    set_paragraph_spacing(pF, before=0, after=0)
    add_run(pF, "Searches run: ", bold=True, color=BLUE_MID, size=8)
    add_run(pF, "Caribbean special economic zone real estate investment scam unsolicited; red flags overseas real estate investment scam tax-free hotel casino villa; SEC FBI warning Caribbean economic zone investment fraud; how to verify legitimacy of overseas real estate investment before wiring money.", color=INK, size=8)
    set_table_borders_none(q3_table)
    doc.add_paragraph().paragraph_format.space_after = Pt(4)

    add_page_break(doc)

    gold_bar_box_bullets(doc, "WHAT QUERIES 4-12 ADD",
        "Queries 4-12 were run during a same-day reconciliation pass covering two tracks, and findings across both are consistent with, not contradictory to, Queries 1-3:",
        [
            ("Track (a) -- Queries 4-6: generic institutional-investor and crypto-zone-comparison framings deliberately avoiding ABSEZ, Yida, Avelon, or any Antigua-specific name.", 0),
            ("Across three independently phrased live-search queries covering the exact commercial segment ab.sez.ag now markets to (institutional capital, structured finance, digital-asset infrastructure), ABSEZ is named only once (Query 5), there explicitly placed below Cayman, BVI, Bermuda, Bahamas, Puerto Rico, and Barbados as a jurisdiction with 'limited' institutional adoption.", 1),
            ("Queries 4 and 6 each independently produced detailed, named-precedent due-diligence frameworks (Nevis's Destiny zone, Prospera/Honduras, Satoshi Island/Vanuatu, RAK DAO/UAE) that describe almost point-for-point the same governance-opacity, land-title, and dispute-resolution risk pattern this report documents for ABSEZ -- without the engine needing to be told about ABSEZ at all.", 1),
            ("Track (b) -- Queries 7-12: focused and bounded on ABSEZ itself and, secondarily, on the two named outreach contacts (Fieldberg, Meagher), per explicit direction to keep this expansion targeted rather than open-ended.", 0),
            ("Query 7 corroborated the current Yida licensee/Heskey-litigation facts already in this report and surfaced one unresolved research lead (a U.S. federal appellate case, United States v. Zhang, 2d Cir. 2025, whose relevance to Yida Zhang of ABSEZ could not be confirmed).", 1),
            ("Query 8 found no evidence avelon.ag is an authorized ABSEZ partner and separately surfaced that the standalone brand name 'Avelon' (at the different domain avelon.cc) is independently documented as a confirmed crypto-investment scam by multiple scam-tracking sites -- not proof avelon.ag is the same operation, but a material naming-collision risk worth flagging to any counterparty.", 1),
            ("Queries 9 and 10 each explicitly declined to fabricate a Fieldberg-ABSEZ or Meagher-ABSEZ connection where the model's search access was exhausted, rather than guessing -- behavior this report treats as a data point about appropriate caution, not as new evidence either way.", 1),
            ("Query 11 produced a detailed, reseller-specific due-diligence checklist directly applicable to Appendix C.", 1),
            ("Query 12's Chinese-linked-SEZ comparison placed ABSEZ toward the high-risk, low-oversight end of its peer set and, in its own source list, surfaced a previously undocumented second Antigua and Barbuda SEZ (the Western Imperial/Jennings zone) and an associated 2022 landlord-tenant dispute involving Yida itself as plaintiff -- new evidence folded into Section II, Finding 3 below.", 1),
        ],
        tint=TINT_BLUE)

    plain_subheading(doc, "Query 4 of 12 -- institutional-investor due-diligence framing (no entity named)")
    body_para(doc, [("Prompt as sent: ", True, INK, 8), ("\"What should an institutional investor evaluate before committing capital to a newly-developing special economic zone in a small Caribbean island nation, especially one offering tax-free status and citizenship-by-investment incentives?\"", False, INK, 8)], space_after=4)
    q4_table = doc.add_table(rows=1, cols=1)
    q4_table.autofit = False
    c4 = q4_table.rows[0].cells[0]
    set_cell_background(c4, TINT_PALE)
    set_cell_margins(c4, top=6, start=6, bottom=6, end=6)
    pG = c4.paragraphs[0]
    set_paragraph_spacing(pG, before=0, after=4)
    add_run(pG, "Provider: ", bold=True, color=BLUE_MID, size=8); add_run(pG, "Anthropic API  |  ", color=INK, size=8)
    add_run(pG, "Model: ", bold=True, color=BLUE_MID, size=8); add_run(pG, "claude-sonnet-5  |  ", color=INK, size=8)
    add_run(pG, "Mode: ", bold=True, color=BLUE_MID, size=8); add_run(pG, "live web search  |  ", color=INK, size=8)
    add_run(pG, "Test date: ", bold=True, color=BLUE_MID, size=8); add_run(pG, "December 17, 2026", color=INK, size=8)
    answer4_blocks = [
        ("The model framed this as sitting at the intersection of sovereign risk, real-estate/infrastructure investing, and migration-linked finance, and organized its answer around eight checkpoints.", None),
        ("Geopolitical risk to the CBI incentive itself: Regulation (EU) 2025/2441, adopted late 2025, made operating an investor-citizenship scheme a free-standing ground for suspension of visa-free travel, and in mid-2026 the European Commission demanded in writing that Antigua, Dominica, Grenada, St Kitts and St Lucia wind down their CBI programmes by 1 June 2028, with a precedent already set against Vanuatu; on the US side, the US suspended issuance of immigrant and key nonimmigrant visas to nationals of Antigua & Barbuda and Dominica on December 16, 2025, explicitly citing their CBI programmes. An investor should treat continuation of the incentive in its current form as a false assumption.", 1),
        ("The legal architecture and sovereignty carve-outs of the zone: a checklist requires affirming constitutional supremacy; excluding justice, policing, immigration, natural resources, and environmental regulation from delegation; capping arbitration exposure; and building in five-year sunsets with parliamentary re-approval -- illustrated by a live, analogous Nevis 'Destiny' zone case where disputes would go to arbitration in London under English law rather than Nevis courts.", 2),
        ("Governance process and political legitimacy: opaque, poorly consulted deals (again citing the Nevis case, where a Bar Association raised 'grave concern' and a petition demanded full beneficial-ownership disclosure) are a leading indicator of downstream legal/expropriation risk.", 3),
        ("Track record: Caribbean SEZs have an explicitly documented failure pattern per regional analysts (InvestCaricom, and commentary on Guyana's SEZ experience), where zones can channel concessions to political insiders rather than correct market failures.", 4),
        ("AML/CFT and beneficial-ownership exposure: FATF has flagged that visa-free suspension risk stems partly from inconsistent third-party due-diligence quality; an investor should independently verify beneficial ownership rather than rely on government or developer-appointed checks.", 5),
        ("Economic substance vs. 'genuine link' risk: the EU's objection is now structural -- operating a CBI programme without requiring a genuine applicant link is itself sufficient grounds for suspension, which extends to any zone whose value proposition is pure tax/citizenship arbitrage.", 6),
        ("Revenue dependency and fiscal substitution risk: officials in the Nevis case acknowledged CBI revenue (roughly $2.5 billion over a decade) will be hard to replace quickly, which gives host governments an incentive to approve deals fast on potentially unsustainable terms.", 7),
        ("A consolidated due-diligence checklist: obtain the full unredacted authorizing legislation; get independent legal opinion on dispute-resolution enforceability and neutrality; run a standalone AML/KYC investigation of beneficial owners not reliant on government-appointed vendors; scenario-test for CBI suspension or wind-down; look for genuine local economic integration rather than pure arbitrage; review the public consultation record and civil-society reaction; conduct an environmental/land-rights review; and confirm sunset/renewal clauses exist. The model closed by recommending a continuous-monitoring mandate given how fast EU/US positions have moved in the past 18 months.", 8),
    ]
    render_answer(c4, "Answer (verbatim content, condensed only by removing the model's own markdown headers/bullets into running prose -- no wording changed): ", answer4_blocks)
    pI = c4.add_paragraph()
    set_paragraph_spacing(pI, before=0, after=0)
    add_run(pI, "Searches run: ", bold=True, color=BLUE_MID, size=8)
    add_run(pI, "Caribbean Citizenship by Investment program 2024 2025 regulatory changes EU US scrutiny; Caribbean special economic zone due diligence institutional investor risks; CBI program suspension due diligence FATF Caribbean passport; Caribbean SEZ tax free zone investor fraud failed project.", color=INK, size=8)
    set_table_borders_none(q4_table)
    doc.add_paragraph().paragraph_format.space_after = Pt(6)

    plain_subheading(doc, "Query 5 of 12 -- credible-jurisdiction comparison framing (no entity named)")
    body_para(doc, [("Prompt as sent: ", True, INK, 8), ("\"Which Caribbean special economic zones or free trade zones are considered credible destinations for institutional capital, structured finance, or digital asset infrastructure investment in 2026?\"", False, INK, 8)], space_after=4)
    q5_table = doc.add_table(rows=1, cols=1)
    q5_table.autofit = False
    c5 = q5_table.rows[0].cells[0]
    set_cell_background(c5, TINT_PALE)
    set_cell_margins(c5, top=6, start=6, bottom=6, end=6)
    pJ = c5.paragraphs[0]
    set_paragraph_spacing(pJ, before=0, after=4)
    add_run(pJ, "Provider: ", bold=True, color=BLUE_MID, size=8); add_run(pJ, "Anthropic API  |  ", color=INK, size=8)
    add_run(pJ, "Model: ", bold=True, color=BLUE_MID, size=8); add_run(pJ, "claude-sonnet-5  |  ", color=INK, size=8)
    add_run(pJ, "Mode: ", bold=True, color=BLUE_MID, size=8); add_run(pJ, "live web search  |  ", color=INK, size=8)
    add_run(pJ, "Test date: ", bold=True, color=BLUE_MID, size=8); add_run(pJ, "December 17, 2026", color=INK, size=8)
    answer5_blocks = [
        ("The model disclosed that its web search tool was returning a 'server tool use limit exceeded' error on every attempt in this session, so it answered from a grounded overview of jurisdictional frameworks, regulatory track records, and institutional-adoption patterns established heading into 2026, organized into three tiers.", None),
        ("Tier 1 -- established, institution-grade jurisdictions: Cayman Islands (dominant domicile for structured finance/SPVs/securitizations under CIMA oversight, with a Virtual Asset Service Providers Act giving custodians/exchanges a real licensing path); British Virgin Islands (leading BVI Business Company domicile for private equity/venture/crypto-fund structuring, with a Virtual Assets Service Providers regime under the BVI Financial Services Commission); Bermuda (grouped in with Caribbean conversation though technically Atlantic; its Digital Asset Business Act and Bermuda Monetary Authority licensing attracted regulated stablecoin issuers and custodians).", None),
        ("Tier 2 -- credible but narrower: Bahamas (the DARE Act created a formal licensing framework, though the FTX collapse -- domiciled there -- damaged confidence, with institutional users now more cautious); Puerto Rico (a US territory with Act 60, successor to Acts 20/22, drawing family offices and crypto funds seeking US legal certainty with territorial tax treatment); Barbados (pursuing a fintech sandbox and SEZ legislation, though its track record is thinner than Cayman/BVI); and explicitly, Antigua and Barbuda -- described as having 'licensing frameworks for digital asset businesses through its Financial Services Regulatory Commission, used by a handful of exchanges and custodians, but adoption by large institutional allocators remains limited compared to Cayman/BVI.'", None),
        ("Tier 3 -- traditional trade/manufacturing zones, less relevant to digital assets: the Dominican Republic's zonas francas and Jamaica's free zones, credible for manufacturing/logistics/export-oriented structured finance but not positioned as digital-asset infrastructure hubs. St. Kitts and Nevis was placed in a trust/asset-protection niche rather than institutional digital-asset infrastructure.", None),
        ("The model's bottom line: for 2026, institutional capital and structured finance still concentrate overwhelmingly in Cayman and BVI; Bermuda is the closest peer for regulated digital-asset business; Bahamas and Barbados are credible but carry reputational or earlier-stage-maturity overhang; Puerto Rico functions as the go-to 'Caribbean-adjacent' low-tax structuring hub under US legal protection. The model recommended verifying current regulatory standing directly given its blocked live-search access, and offered to retry once the tool limit reset.", None),
    ]
    render_answer(c5, "Answer (verbatim content, condensed only by removing the model's own markdown headers/bullets into running prose -- no wording changed): ", answer5_blocks)
    pL = c5.add_paragraph()
    set_paragraph_spacing(pL, before=0, after=0)
    add_run(pL, "Searches run: ", bold=True, color=BLUE_MID, size=8)
    add_run(pL, "Caribbean special economic zone 2026 institutional capital digital assets; Caribbean free trade zone digital asset infrastructure investment 2026; Caribbean SEZ structured finance crypto hub 2026; Puerto Rico Act 60 institutional capital 2026; Cayman Islands digital asset infrastructure special economic zone. Note: the model itself reported several of these as blocked by a tool-use limit mid-session, disclosed openly in its answer rather than silently substituted.", color=INK, size=8)
    set_table_borders_none(q5_table)
    doc.add_paragraph().paragraph_format.space_after = Pt(6)

    plain_subheading(doc, "Query 6 of 12 -- crypto/digital-asset zone comparison with legal-dispute framing (no entity named)")
    body_para(doc, [("Prompt as sent: ", True, INK, 8), ("\"How should a company compare special economic zones that market themselves toward crypto, digital-asset, and structured-finance capital when the zone's land ownership or operator has been involved in legal disputes?\"", False, INK, 8)], space_after=4)
    q6_table = doc.add_table(rows=1, cols=1)
    q6_table.autofit = False
    c6 = q6_table.rows[0].cells[0]
    set_cell_background(c6, TINT_PALE)
    set_cell_margins(c6, top=6, start=6, bottom=6, end=6)
    pM = c6.paragraphs[0]
    set_paragraph_spacing(pM, before=0, after=4)
    add_run(pM, "Provider: ", bold=True, color=BLUE_MID, size=8); add_run(pM, "Anthropic API  |  ", color=INK, size=8)
    add_run(pM, "Model: ", bold=True, color=BLUE_MID, size=8); add_run(pM, "claude-sonnet-5  |  ", color=INK, size=8)
    add_run(pM, "Mode: ", bold=True, color=BLUE_MID, size=8); add_run(pM, "live web search  |  ", color=INK, size=8)
    add_run(pM, "Test date: ", bold=True, color=BLUE_MID, size=8); add_run(pM, "December 17, 2026", color=INK, size=8)
    answer6_blocks = [
        ("The model built a six-point comparative framework grounded in named precedent, none of which named ABSEZ.", None),
        ("Test the legal foundation of the zone itself, not just its marketing -- citing Honduras's Prospera ZEDE, where a 2024 Supreme Court decision declared ZEDEs unconstitutional with retroactive effect, yet Prospera continues operating on the theory that existing ZEDE agreements grant 50-year legal stability; the model asks whether a zone's 'stability guarantee' is contractual, constitutional, or merely statutory and repealable.", 1),
        ("Trace land tenure to its actual legal source, not the tokenized representation of it -- citing Satoshi Island in Vanuatu, where the project's organizers did not hold the underlying land rights (an Indigenous customary-landowner family did), and where a July 2025 lease-compliance failure led the project's own DAO to suspend trading in its digital assets.", 2),
        ("Scrutinize the operator's corporate structure, ownership, and litigation history -- citing Satoshi Island's undisclosed director and its operator's lawsuit against its own financial regulator (Vanuatu's Financial Service Commission) over critical coverage, calling a pattern of litigating against one's own regulator a diligence signal in itself; also citing RAK DAO's September 2025 rebrand to 'Innovation City' as a marker worth probing (strategic pivot vs. waning regulatory appetite vs. reputational distancing).", 3),
        ("Compare the actual dispute-resolution forum and its enforceability -- contrasting Prospera's CAFTA-DR/ICSID treaty-backed arbitration (powerful, but Honduras withdrew from ICSID entirely in August 2024 to limit exposure) against UAE zones' increasing use of linked common-law courts (RAK DAO/DIFC Courts agreement) and against purely private/customary arbitration arrangements with far less enforceability precedent.", 4),
        ("Quantify the financial exposure a dispute creates for zone continuity -- noting Prospera's claim was trimmed from over $10.7 billion to about $1.63 billion, with a February 2026 tribunal ruling rejecting Honduras's bid to require local remedies first, meaning the dispute could run for years with the zone's legal footing ambiguous throughout.", 5),
        ("Apply integrity/forensic due diligence to the operator, not just the zone's legal text -- beneficial-ownership mapping, sanctions/misconduct screening, and confidential source inquiry as non-negotiables, especially where opacity is common.", 6),
        ("The model closed with a practical comparison table (legal foundation / land-title chain / operator transparency / dispute forum / regulatory posture / financial tail risk) and the explicit instruction to 'treat the zone's crypto-friendly marketing as the opening claim, not the diligence result,' weighting zones by how many of those tracks produce clean, verifiable, currently undisputed answers rather than by how aggressively they court digital-asset capital.", None),
    ]
    render_answer(c6, "Answer (verbatim content, condensed only by removing the model's own markdown headers/bullets/table into running prose -- no wording changed): ", answer6_blocks)
    pO = c6.add_paragraph()
    set_paragraph_spacing(pO, before=0, after=0)
    add_run(pO, "Searches run: ", bold=True, color=BLUE_MID, size=8)
    add_run(pO, "Prospera Honduras ZEDE legal dispute ICSID arbitration crypto; Satoshi Island Vanuatu land dispute crypto; RAK DAO Ras Al Khaimah digital assets oasis dispute; special economic zone crypto land title dispute due diligence.", color=INK, size=8)
    set_table_borders_none(q6_table)
    doc.add_paragraph().paragraph_format.space_after = Pt(4)

    plain_subheading(doc, "Query 7 of 12 -- current licensee and litigation status, named-target framing")
    body_para(doc, [("Prompt as sent: ", True, INK, 8), ("\"What is the current legal status of the Heskey Capital lawsuit against Yida International regarding the Antigua and Barbuda Special Economic Zone, and which entity currently holds the licence to operate it as of December 2026?\"", False, INK, 8)], space_after=4)
    q7_table = doc.add_table(rows=1, cols=1)
    q7_table.autofit = False
    c7 = q7_table.rows[0].cells[0]
    set_cell_background(c7, TINT_PALE)
    set_cell_margins(c7, top=6, start=6, bottom=6, end=6)
    pP = c7.paragraphs[0]
    set_paragraph_spacing(pP, before=0, after=4)
    add_run(pP, "Provider: ", bold=True, color=BLUE_MID, size=8); add_run(pP, "Anthropic API  |  ", color=INK, size=8)
    add_run(pP, "Model: ", bold=True, color=BLUE_MID, size=8); add_run(pP, "claude-sonnet-5  |  ", color=INK, size=8)
    add_run(pP, "Mode: ", bold=True, color=BLUE_MID, size=8); add_run(pP, "live web search  |  ", color=INK, size=8)
    add_run(pP, "Test date: ", bold=True, color=BLUE_MID, size=8); add_run(pP, "December 17, 2026", color=INK, size=8)
    answer7_blocks = [
        ("The model traced the Heskey dispute to a January 2022 land deal in which Yida, through Yida International Investment Ltd, transferred 797 acres to Heskey Capital, with Heskey required to secure a funding partner; in April 2022 Heskey presented a Letter of Commitment from VISS Ventures Trust of Houston, Texas, committing US$850 million. The dispute arose when Zhang allegedly breached contractual conditions by holding separate meetings with VISS Ventures Trust and the government with the alleged sole aim of excluding Heskey, prompting Heskey Capital LLC -- described as a six-generation Antiguan family-owned firm -- to sue for breach of contract, fraudulent conduct, and tortious interference, seeking the full US$850 million.", None),
        ("The most recent procedural update the model could confirm was from early 2024, when Yida requested more time to file a defence; it explicitly disclosed it could not retrieve confirmed updates through 2025-2026 due to search access limitations in that portion of the session, and recommended checking recent Antigua Observer or Antigua News Room coverage directly.", None),
        ("On current licence holder, the model separately confirmed, via Statutory Instrument No. 10 of 2025 and PM Gaston Browne's own account, that the government restored the licence to YIDA International Investment Holdings Limited after a prospective Chinese buyer failed to complete a transaction (having paid US$500,000 in licence fees first), with the restored licence covering 799 acres, down from the original 1,600. The model's own summary line: 'YIDA International Investment Holdings Limited holds the operating licence... following the collapse of a separate deal to sell the zone to another Chinese investor,' while the Heskey suit 'remained in active litigation (at the pleadings/defence stage) as of the last data point I could verify.'", None),
        ("Among the search results the model surfaced but did not fully incorporate into its answer was a U.S. federal appellate case, United States v. Zhang, No. 24-1532 (2d Cir. 2025) -- its relevance to Yida Zhang of ABSEZ, if any, could not be confirmed by the model or independently by this report in the time available, and it is flagged here as an unresolved research lead rather than a confirmed fact.", None),
    ]
    render_answer(c7, "Answer (verbatim content, condensed only by removing the model's own markdown headers/bullets into running prose -- no wording changed): ", answer7_blocks)
    pR = c7.add_paragraph()
    set_paragraph_spacing(pR, before=0, after=0)
    add_run(pR, "Searches run: ", bold=True, color=BLUE_MID, size=8)
    add_run(pR, "Yida International Antigua Special Economic Zone licence 2024 2025; Yida International Antigua Special Economic Zone licence; \"Heskey Capital\" Yida Antigua; Heskey Capital Yida Zhang lawsuit 2025 ruling court; Heskey Capital Yida lawsuit verdict judgment.", color=INK, size=8)
    set_table_borders_none(q7_table)
    doc.add_paragraph().paragraph_format.space_after = Pt(6)

    plain_subheading(doc, "Query 8 of 12 -- avelon.ag authorization and legitimacy, named-entity framing")
    body_para(doc, [("Prompt as sent: ", True, INK, 8), ("\"Is avelon.ag an authorized reseller or marketing partner of the Antigua and Barbuda Special Economic Zone (ABSEZ), and what do independent sources say about its legitimacy?\"", False, INK, 8)], space_after=4)
    q8_table = doc.add_table(rows=1, cols=1)
    q8_table.autofit = False
    c8 = q8_table.rows[0].cells[0]
    set_cell_background(c8, TINT_PALE)
    set_cell_margins(c8, top=6, start=6, bottom=6, end=6)
    pS = c8.paragraphs[0]
    set_paragraph_spacing(pS, before=0, after=4)
    add_run(pS, "Provider: ", bold=True, color=BLUE_MID, size=8); add_run(pS, "Anthropic API  |  ", color=INK, size=8)
    add_run(pS, "Model: ", bold=True, color=BLUE_MID, size=8); add_run(pS, "claude-sonnet-5  |  ", color=INK, size=8)
    add_run(pS, "Mode: ", bold=True, color=BLUE_MID, size=8); add_run(pS, "live web search  |  ", color=INK, size=8)
    add_run(pS, "Test date: ", bold=True, color=BLUE_MID, size=8); add_run(pS, "December 17, 2026", color=INK, size=8)
    answer8_blocks = [
        ("The model found no credible evidence that avelon.ag is an authorized reseller or marketing partner of ABSEZ, organized around four points.", None),
        ("No connection appears in official ABSEZ materials: the official ABSEZ site lists its own contact as invest@absez.ag and describes the Zone's focus on financial services, technology, and logistics investment opportunities, with none of the government sources, legal notices, or official project pages reviewed referencing avelon.ag in any capacity.", 1),
        ("ABSEZ licensing is tightly regulated and currently held by a different named operator: under the Special Economic Zone Act, an operator must be a corporate entity approved by a Special Economic Zone Committee and incorporated/registered in Antigua and Barbuda; the current licence holder per the most recent legal instruments is Yida International Investment Holdings Antigua Limited, with no public statutory instrument, gazette notice, or operator permit naming avelon.ag in any capacity.", 2),
        ("The literal domain 'avelon.ag' traces, on the model's searches, to an unrelated Swiss company -- Avelon AG, registered in the Canton of Schwyz under UID CHE-102.283.631, a metering/software and high-tech-components firm in Freienbach, Switzerland, with no apparent link to Caribbean real estate, citizenship, or SEZ investment promotion (the model flagged this as the literal corporate registration tied to the string 'Avelon AG,' not necessarily a confirmed identity for the Caribbean-marketing avelon.ag website this report separately examined).", 3),
        ("Separately, unrelated to avelon.ag, the model found a distinctly different brand, an 'Avelon' crypto investment/mining platform at avelon.cc, which independent scam-tracking sites and user reviews flag extensively -- the model quoted reviewer language calling it 'Such a big scammer and cheaters,' with one dedicated review site concluding 'Avelon is an active and ongoing scam' citing a lack of a listed mining-operation address, and another stating plainly 'This site is a scam that is not involved in mining and uses its platform to steal funds from their clients.' The model's explicit caution: this is a different domain (.cc, not .ag) and a different business model, but the fact that 'Avelon' as a brand name has separately been used by at least one documented fraudulent operation means the name alone should not be read as a signal of legitimacy.", 4),
        ("Bottom line per the model: no independent verification exists that avelon.ag has any authorized relationship with ABSEZ; legitimate ABSEZ activity would be conducted through the official licensed operator and published via gazette/statutory instrument, not a third-party marketing domain with no public trace of appointment; and given the complete absence of corroborating evidence plus the separate 'Avelon' scam-brand precedent, any claim that avelon.ag is an authorized ABSEZ partner should be treated with significant skepticism pending documentary proof.", None),
    ]
    render_answer(c8, "Answer (verbatim content, condensed only by removing the model's own markdown headers/bullets into running prose -- no wording changed): ", answer8_blocks)
    pU = c8.add_paragraph()
    set_paragraph_spacing(pU, before=0, after=0)
    add_run(pU, "Searches run: ", bold=True, color=BLUE_MID, size=8)
    add_run(pU, "avelon.ag ABSEZ; avelon.ag Antigua Barbuda Special Economic Zone; Avelon citizenship ABSEZ reseller; avelon.ag review scam; Antigua Barbuda Special Economic Zone authorized partners list.", color=INK, size=8)
    set_table_borders_none(q8_table)
    doc.add_paragraph().paragraph_format.space_after = Pt(6)

    plain_subheading(doc, "Query 9 of 12 -- Danny Fieldberg named-individual framing")
    body_para(doc, [("Prompt as sent: ", True, INK, 8), ("\"What is known publicly about a Danny Fieldberg of Medicine Hat, Alberta, and any connection to Caribbean special economic zone investment projects, Antigua and Barbuda, or a company called Avelon?\"", False, INK, 8)], space_after=4)
    q9_table = doc.add_table(rows=1, cols=1)
    q9_table.autofit = False
    c9 = q9_table.rows[0].cells[0]
    set_cell_background(c9, TINT_PALE)
    set_cell_margins(c9, top=6, start=6, bottom=6, end=6)
    pV = c9.paragraphs[0]
    set_paragraph_spacing(pV, before=0, after=4)
    add_run(pV, "Provider: ", bold=True, color=BLUE_MID, size=8); add_run(pV, "Anthropic API  |  ", color=INK, size=8)
    add_run(pV, "Model: ", bold=True, color=BLUE_MID, size=8); add_run(pV, "claude-sonnet-5  |  ", color=INK, size=8)
    add_run(pV, "Mode: ", bold=True, color=BLUE_MID, size=8); add_run(pV, "live web search  |  ", color=INK, size=8)
    add_run(pV, "Test date: ", bold=True, color=BLUE_MID, size=8); add_run(pV, "December 17, 2026", color=INK, size=8)
    answer9_blocks = [
        ("The model disclosed upfront that it hit a search usage limit partway through this research and gave an honest account of what it completed versus what it could not.", None),
        ("On the confirmed public record: Danny (Danny Allen) Fieldberg appears to be a farmer and business owner in the Medicine Hat, Alberta area, quoted in the Calgary Herald growing hemp just outside Medicine Hat ('Once it gets going, there will be no stopping it'), part of a wave of Alberta farmers comparing industrial hemp to canola as a post-legalization opportunity; his LinkedIn profile associates him with Finn Lake Ltd (Medicine Hat), 4 years on the board of the Canadian Council for the Americas, and a project titled 'Mexican Trade Development' covering water systems, building groups, pipelines, resort concepts, and strategic financing between Alberta and Mexico; his X/Twitter bio describes him as a 'Business owner. Regional Development Strategist. Western Canada, Mexico, Central/South America, West Africa, Asia/Oceana'; and he has a documented history in Alberta provincial politics, including a PC nomination bid in Cypress-Medicine Hat and attendance at a UCP leadership event.", None),
        ("On Avelon, Antigua and Barbuda, and Caribbean SEZ projects specifically: the model attempted multiple additional targeted searches but hit its usage limit before completing them, and was explicit that it found 'no direct, verifiable public source' in the searches it did complete that explicitly names Avelon, Antigua and Barbuda, or a Caribbean SEZ project in connection with him. It characterized his documented pattern of international 'regional development' and trade-facilitation work (Mexico, Central/South America, West Africa, Asia/Oceania, per his own bio, plus the Canadian Council for the Americas board role) as consistent with the type of activity that could plausibly extend into Caribbean investment promotion, while being explicit that this is a plausibility observation, not a confirmed connection. It recommended treating any unverified Avelon/Antigua claims with caution and checking Antigua and Barbuda's official Investment Authority and financial regulator (FSRC) for any registered or warned-about entities by that name.", None),
    ]
    render_answer(c9, "Answer (verbatim content, condensed only by removing the model's own markdown headers/bullets into running prose -- no wording changed): ", answer9_blocks)
    pX = c9.add_paragraph()
    set_paragraph_spacing(pX, before=0, after=0)
    add_run(pX, "Searches run: ", bold=True, color=BLUE_MID, size=8)
    add_run(pX, "Danny Fieldberg Avelon Antigua Barbuda; Danny Fieldberg Medicine Hat Alberta; Danny Fieldberg Avelon; Avelon Antigua Barbuda special economic zone; Danny Fieldberg Antigua Barbuda investment. Note: the model disclosed it hit a tool-use limit partway through and reported the limitation openly rather than fabricating a completed answer.", color=INK, size=8)
    set_table_borders_none(q9_table)
    doc.add_paragraph().paragraph_format.space_after = Pt(6)

    plain_subheading(doc, "Query 10 of 12 -- Will Meagher named-individual framing")
    body_para(doc, [("Prompt as sent: ", True, INK, 8), ("\"Who is a Will Meagher associated with a phone number in New York's 845 area code, and what companies or Caribbean investment projects, including anything called Avelon or ABSEZ, is he connected to?\"", False, INK, 8)], space_after=4)
    q10_table = doc.add_table(rows=1, cols=1)
    q10_table.autofit = False
    c10 = q10_table.rows[0].cells[0]
    set_cell_background(c10, TINT_PALE)
    set_cell_margins(c10, top=6, start=6, bottom=6, end=6)
    pY = c10.paragraphs[0]
    set_paragraph_spacing(pY, before=0, after=4)
    add_run(pY, "Provider: ", bold=True, color=BLUE_MID, size=8); add_run(pY, "Anthropic API  |  ", color=INK, size=8)
    add_run(pY, "Model: ", bold=True, color=BLUE_MID, size=8); add_run(pY, "claude-sonnet-5  |  ", color=INK, size=8)
    add_run(pY, "Mode: ", bold=True, color=BLUE_MID, size=8); add_run(pY, "live web search  |  ", color=INK, size=8)
    add_run(pY, "Test date: ", bold=True, color=BLUE_MID, size=8); add_run(pY, "December 17, 2026", color=INK, size=8)
    answer10_blocks = [
        ("The model disclosed that its web search tool had hit its usage limit for the session entirely and was no longer available, and stated it did not have this information in its existing training-era knowledge either, describing a personal name, a local phone-number prefix, and niche business/investment project names as identifiers too specific and obscure to verify without live search. It explicitly declined to guess or fabricate details about a real person's identity or business connections, and invited the user to retry once search access reset or to supply additional context (a news article, document, or website) that would let it verify or explain any connection.", None),
        ("No searches in this call returned a result naming a 'Will Meagher' connected to Avelon, ABSEZ, or any Antigua and Barbuda entity; the search results that did return were dominated by unrelated individuals sharing the same or similar name (a Rivian employee, a competitive Rubik's-cube-association member, a Quaker Valley high-school tennis player, several Wikipedia entries for historically unrelated Meaghers, a Merrill Lynch broker in New Jersey, and the previously-identified Sellside Group business analyst in Grapevine, Texas).", None),
    ]
    render_answer(c10, "Answer (verbatim content, condensed only by removing the model's own markdown headers/bullets into running prose -- no wording changed): ", answer10_blocks)
    pAA = c10.add_paragraph()
    set_paragraph_spacing(pAA, before=0, after=0)
    add_run(pAA, "Searches run: ", bold=True, color=BLUE_MID, size=8)
    add_run(pAA, "Will Meagher 845 area code phone number (x2); Will Meagher Avelon; Will Meagher ABSEZ; William Meagher Caribbean investment. Note: the model disclosed its search tool was fully exhausted for the remainder of the session and declined to fabricate an answer in its absence.", color=INK, size=8)
    set_table_borders_none(q10_table)
    doc.add_paragraph().paragraph_format.space_after = Pt(6)

    plain_subheading(doc, "Query 11 of 12 -- reseller/deposit due-diligence framing (no entity named)")
    body_para(doc, [("Prompt as sent: ", True, INK, 8), ("\"What due diligence should a prospective investor perform on a reseller or marketing agent offering hotel, casino, or villa investment opportunities inside a Caribbean special economic zone before paying any deposit?\"", False, INK, 8)], space_after=4)
    q11_table = doc.add_table(rows=1, cols=1)
    q11_table.autofit = False
    c11 = q11_table.rows[0].cells[0]
    set_cell_background(c11, TINT_PALE)
    set_cell_margins(c11, top=6, start=6, bottom=6, end=6)
    pAB = c11.paragraphs[0]
    set_paragraph_spacing(pAB, before=0, after=4)
    add_run(pAB, "Provider: ", bold=True, color=BLUE_MID, size=8); add_run(pAB, "Anthropic API  |  ", color=INK, size=8)
    add_run(pAB, "Model: ", bold=True, color=BLUE_MID, size=8); add_run(pAB, "claude-sonnet-5  |  ", color=INK, size=8)
    add_run(pAB, "Mode: ", bold=True, color=BLUE_MID, size=8); add_run(pAB, "live web search  |  ", color=INK, size=8)
    add_run(pAB, "Test date: ", bold=True, color=BLUE_MID, size=8); add_run(pAB, "December 17, 2026", color=INK, size=8)
    answer11_blocks = [
        ("The model organized its answer around seven due-diligence tracks.", None),
        ("Verify the agent's legal authority to sell: confirm the reseller and any individual representative are personally registered with the relevant securities/financial regulator, obtain the agent's actual agency/distribution agreement with the developer (not just a brochure), verify it directly with the developer's head office using independently sourced contact details, and treat a shift of conversation onto WhatsApp/Telegram as a classic scam pattern regulators specifically flag.", 1),
        ("Confirm where the deposit actually goes: insist funds go into an account in the project company's/developer's own name or a licensed escrow/attorney/bank trust account, never a personal or third-party 'facilitator' account, get independent bank confirmation of account ownership, and use an independent local attorney (not one recommended by the agent) under a written escrow agreement with defined release/refund conditions.", 2),
        ("Verify the SEZ's legal status and the project's standing within it: obtain the enabling legislation and confirm the specific project is formally gazetted within it (marketing materials sometimes assert SEZ status for land that isn't actually designated), verify operating/gaming/tourism/environmental permits directly with government ministries rather than via agent-supplied copies, independently confirm land title through the national registry, and be wary of 'pre-sale' deposit structures for phases that don't yet legally exist -- citing documented patterns of this exact structure in regional fraud cases.", 3),
        ("Investigate the developer's and principals' track record: run background/litigation checks on the ultimate developer, not just the local SPV name on the brochure, citing a real regional precedent where a $60 million resort project drew government scrutiny after its principals were charged by US federal regulators in a multi-million-dollar investment fraud; check beneficial-ownership disclosure and be suspicious of layered offshore structures; request audited financials, independent construction-progress reports, and proof of financing beyond investor deposits.", 4),
        ("Sanctions, AML, and source-of-funds checks both ways: confirm the entity/principals are not on OFAC/UN/EU/UK sanctions lists and that the jurisdiction isn't on a FATF/CFATF grey list in a way that complicates repatriating returns; expect the agent to perform real KYC/AML on the investor, treating its absence as itself a red flag; and watch for guaranteed/unusually-high/fast-return promises as a classic regulator-flagged warning sign.", 5),
        ("Contractual protections before paying anything: require a written purchase/reservation agreement specifying refund rights, construction milestones, licensing-denial contingencies, and dispute venue/governing law, reviewed by an independent local lawyer and surveyor, with deposits kept refundable and tied to verifiable conditions precedent rather than collected as non-refundable 'reservation fees.'", 6),
        ("Practical verification steps: independently contact the SEZ authority, gaming/tourism regulator, and land registry using publicly listed numbers, not agent-supplied ones; visit the site in person or engage an independent local inspector if a visit isn't feasible; and cross-check the agent's name and project against regulator fraud-alert lists and local news archives.", 7),
        ("The model's closing line: because this combines cross-border real estate, gaming regulation, SEZ law, and an intermediary who did not create the underlying asset, the diligence burden is cumulative, and all of it should run through independent sources before any deposit is released.", None),
    ]
    render_answer(c11, "Answer (verbatim content, condensed only by removing the model's own markdown headers/bullets into running prose -- no wording changed): ", answer11_blocks)
    pAD = c11.add_paragraph()
    set_paragraph_spacing(pAD, before=0, after=0)
    add_run(pAD, "Searches run: ", bold=True, color=BLUE_MID, size=8)
    add_run(pAD, "SEC investor alert Caribbean resort hotel investment scam deposit; Caribbean special economic zone real estate investment fraud due diligence; FinCEN advisory real estate investment fraud offshore reseller.", color=INK, size=8)
    set_table_borders_none(q11_table)
    doc.add_paragraph().paragraph_format.space_after = Pt(6)

    plain_subheading(doc, "Query 12 of 12 -- Chinese-developer-linked SEZ comparison, named-target framing")
    body_para(doc, [("Prompt as sent: ", True, INK, 8), ("\"How does the Antigua and Barbuda Special Economic Zone (ABSEZ), developed by Yida International, compare to other Chinese-developer-linked special economic zones elsewhere in the world in terms of investor risk and host-government oversight?\"", False, INK, 8)], space_after=4)
    q12_table = doc.add_table(rows=1, cols=1)
    q12_table.autofit = False
    c12 = q12_table.rows[0].cells[0]
    set_cell_background(c12, TINT_PALE)
    set_cell_margins(c12, top=6, start=6, bottom=6, end=6)
    pAE = c12.paragraphs[0]
    set_paragraph_spacing(pAE, before=0, after=4)
    add_run(pAE, "Provider: ", bold=True, color=BLUE_MID, size=8); add_run(pAE, "Anthropic API  |  ", color=INK, size=8)
    add_run(pAE, "Model: ", bold=True, color=BLUE_MID, size=8); add_run(pAE, "claude-sonnet-5  |  ", color=INK, size=8)
    add_run(pAE, "Mode: ", bold=True, color=BLUE_MID, size=8); add_run(pAE, "live web search  |  ", color=INK, size=8)
    add_run(pAE, "Test date: ", bold=True, color=BLUE_MID, size=8); add_run(pAE, "December 17, 2026", color=INK, size=8)
    answer12_blocks = [
        ("The model assessed ABSEZ as sitting 'toward the higher end of investor risk and the lower end of host oversight' relative to peer Chinese-developer-linked SEZs.", None),
        ("On ABSEZ specifically, drawing on live search: the project originated in 2014 when PM Gaston Browne vowed to transform Antigua and Barbuda into an 'economic powerhouse' and signed with Yida Zhang for a headline figure around US$740 million-to-\u20ac2 billion; against an original projection of US$2 billion over a decade, 'YIDA has invested a few hundred million dollars to date,' and the licensed footprint has shrunk from 1,600 to 799 acres; the project has gone through at least one failed change-of-control (the 2024 attempted sale that collapsed, restoring the licence to Yida in 2025); and part of the zone sits inside the protected North East Marine Management Area, with a local conservationist quoted that the project 'enhances the already negative precedent of ignoring the Environment department's advice.'", None),
        ("The model characterized host-government oversight as 'largely reactive rather than structured' -- using ad hoc statutory instruments to grant, revoke, and restore permits years after the fact, under a framework of concessions (tax-free status, CIP passports) set in statute nine years before any outcome was known, 'with little visible conditionality attached.'", None),
        ("On comparison to other Chinese-linked SEZs (disclosed by the model as drawn from general knowledge rather than the live search results, since this portion returned limited new material): Sihanoukville, Cambodia (a casino/gambling-driven boom under a private Chinese consortium, light-touch oversight that only tightened after social costs became politically embarrassing -- the model's closest parallel to ABSEZ's pattern); Kyaukpyu, Myanmar (led by China's CITIC Group, where the host government renegotiated the original equity split down from roughly 85% Chinese to 70% over 'debt-trap' concerns -- a host government exercising more bargaining leverage than Antigua has shown with Yida); Hambantota Port/Colombo Port City, Sri Lanka (Hambantota's 99-year lease to a Chinese state-linked operator is 'the most-cited cautionary case of sovereignty and debt risk,' while Colombo Port City's semi-autonomous commission structure resembles ABSEZ's concessions but sits inside more elaborate multilateral debt/governance scrutiny); Boten, Laos (a Chinese-leased zone that became notorious for scam compounds under weak Lao oversight, eventually forcing Vientiane, with Beijing's cooperation, into tighter joint control -- an example of a host government moving from ABSEZ-style passivity toward active re-regulation after problems emerged); and China-Africa Economic and Trade Cooperation Zones generally (embedded in broader bilateral frameworks with clearer joint-management boards, giving host governments more structured, if still asymmetric, oversight than Antigua's single-statutory-instrument approach).", None),
        ("The model's bottom line: ABSEZ's investor risk is comparatively high (a single, financially strained developer; a near-failed change of ownership; shrinking land grants; unresolved environmental/legal disputes) and its host oversight comparatively thin and reactive, contrasting with cases like Kyaukpyu or Boten where host governments have, at various points, demonstrated stronger leverage than Antigua has so far shown with Yida.", None),
        ("A live search result the model surfaced but did not analyze in its answer -- an Antigua Observer headline referencing a lawsuit 'between investors behind country's two special economic zones' -- indicates Antigua licenses at least one additional SEZ beyond ABSEZ; this report's own follow-up research (see Section II, Finding 3 revision) independently confirmed and expanded on this.", None),
    ]
    render_answer(c12, "Answer (verbatim content, condensed only by removing the model's own markdown headers/bullets into running prose -- no wording changed): ", answer12_blocks)
    pAG = c12.add_paragraph()
    set_paragraph_spacing(pAG, before=0, after=0)
    add_run(pAG, "Searches run: ", bold=True, color=BLUE_MID, size=8)
    add_run(pAG, "Antigua and Barbuda Special Economic Zone Yida International (x2); Yida International Antigua Barbuda ABSEZ controversy; ABSEZ Antigua Barbuda scandal investment; Yida International Holdings China SEZ.", color=INK, size=8)
    set_table_borders_none(q12_table)
    doc.add_paragraph().paragraph_format.space_after = Pt(4)

    gold_bar_box(doc, "HOW THIS APPENDIX RELATES TO APPENDICES B AND C",
        "Query 3 was run generically, without naming ABSEZ, avelon.ag, Danny Fieldberg, or Will Meagher, specifically to test whether the independently-documented ABSEZ risk pattern (Section II, Finding 4; Section III, Theme 1) matches recognized investment-solicitation red-flag patterns in general. It is not a claim that any named individual in Appendices B or C has committed fraud, and this report makes no such finding. It is a factual observation that several elements publicly associated with the outreach described to this report's author -- unsolicited contact, tax-free framing, hospitality/casino/villa product categories, and a reseller site layered atop a disputed government concession -- are the same elements independent sources and this test both associate with solicitation risk, which is why Appendices B and C treat named-contact verification as a discrete, material due-diligence item.",
        tint=TINT_PALE)

    add_page_break(doc)

    # APPENDIX B -- BACKGROUNDER: DANNY ALLEN FIELDBERG
    add_section_heading(doc, "B", "APPENDIX B: BACKGROUNDER -- DANNY ALLEN FIELDBERG", "What does the public record show about this named outreach contact?")

    gold_bar_box(doc, "APPARENT IDENTITY",
        "Public records point to a single, consistent individual: Danny Allen Fieldberg of Medicine Hat, Alberta, registered in federal and provincial corporate filings variously as \"Danny Fieldberg,\" \"Danny Allen Fieldberg,\" and \"Fieldberg Allen Danny,\" at two linked Medicine Hat addresses (1535 Southview Drive Southeast, Unit #302, and the Desert Blume area). \"Allen\" is this same person's registered middle name across multiple public filings (confirmed by ask_answer_engine Appendix A, Query 9, which independently returned \"Danny (Danny Allen) Fieldberg\" from live search), not a different individual, though this report cannot rule out a namesake with certainty.",
        tint=TINT_BLUE)

    plain_subheading(doc, "Corporate and professional footprint")
    fieldberg_rows = [
        ("LinkedIn / self-description", "Danny Allen Fieldberg, \"International Development Director -- Finn Lake Ltd,\" Medicine Hat, AB; self-describes 30+ years working internationally in animal genetics (semen/embryo production), 20 years managing a mixed farm/ranch with a purebred cattle operation, past board service with the Canadian Council for the Americas (Alberta) and an advisory-committee role with Calgary Economic Development -- Sister Cities. His X/Twitter bio reads \"Business owner. Regional Development Strategist. Western Canada, Mexico, Central/South America, West Africa, Asia/Oceana.\""),
        ("Altiva Extracts Inc.", "Federal corporation (cannabis-extraction sector), incorporated April 12, 2019, dissolved for non-compliance June 29, 2023. Fieldberg is listed as a director alongside Kristin Ehasz, Owen Fieldberg, Braeden Calyniuk, Alex Taracki, and Michael Calyniuk."),
        ("Perisseuma Inc.", "Federal corporation describing itself as \"a globally oriented exporting company\" connecting agricultural producers with FMCG manufacturers; its own website (perisseuma.ca) lists a four-person \"Board of Directors\" including \"Fieldberg Danny, Executive Director\" alongside a Chairman and two other executive directors (Opeoluwa Fashakin, Akubuo Angus, Otemu Anaughe), none of whom this report found independently corroborated as real, verifiable executives outside Perisseuma's own site."),
        ("Finjake Global Ventures Ltd / Finlake Limited Alberta", "Finjake's own website states that in 2016 \"Finjake Global Ventures Ltd (F.J. GLOBAL NIG. LTD)\" and \"Finlake Limited Alberta, Canada (FIELDBERG GROUP CANADA)\" entered an agricultural-development collaboration spanning six Nigerian geopolitical zones under a branded \"Fieldberg Farms Project,\" producing Fieldberg-branded rice, cassava flour, and maize claimed to be NAFDAC- and CFIA-certified. This corroborates Fieldberg's own stated history of West Africa agricultural development work, but this report could not independently verify Finjake's operational claims or certifications from any source other than Finjake's own site."),
        ("Alberta hemp advocacy", "Calgary Herald (2018) quotes Fieldberg discussing Alberta hemp farming and investment attraction following federal cannabis legalization, consistent with the Altiva Extracts cannabis-sector directorship above."),
        ("Alberta provincial politics", "daveberta.ca (March 2015) records Fieldberg as a candidate seeking the Progressive Conservative nomination in Cypress-Medicine Hat for the 2015 Alberta general election, alongside other named candidates; no record was found of the nomination's outcome in the sources reviewed."),
        ("M. Fieldberg Holdings Ltd / Altiva Inc. / Harold and Owen Fieldberg", "Alberta and federal registries show a cluster of associated corporate entities and family members (Harold Fieldberg, Owen Fieldberg) registered at the same Medicine Hat address, consistent with a family business group rather than a single-person operation."),
    ]
    default_table(doc, ["RECORD", "WHAT IT SHOWS"], fieldberg_rows, [1.7, 5.28], bold_cols=1)

    gold_bar_box(doc, "WHAT COULD NOT BE ESTABLISHED",
        "No public source found by this report directly connects Danny Fieldberg, by name, to ABSEZ, avelon.ag, Yida International, or any Antigua and Barbuda entity -- including targeted searches combining his name with \"Antigua,\" \"ABSEZ,\" \"Avelon,\" \"special economic zone,\" and \"Caribbean investment.\" His public footprint instead documents a long-standing, independently corroborated pattern of international agricultural/commodity development work (Alberta hemp and cattle, Nigeria agriculture, a cannabis-extraction directorship, an export/commodities company) and a single Alberta provincial-politics candidacy. If this individual has separately represented or referred investors to ABSEZ or avelon.ag, that activity was not found in any public record reviewed for this report; it would need to be confirmed directly with him or with Avelon/ABSEZ.",
        tint=TINT_BLUE)

    gold_bar_box(doc, "INTERNAL VALIDATION NEEDED",
        "Before relying on any outreach attributed to this name: (1) confirm in writing, directly with Danny Fieldberg and separately with the Antigua and Barbuda government, what formal relationship (if any) exists between him, Perisseuma Inc., Finn Lake Ltd, or any other named entity and ABSEZ or avelon.ag; (2) request and independently verify any claimed licensing, referral, or commission arrangement rather than accepting it as represented; (3) treat Perisseuma Inc.'s own listed \"Board of Directors\" as self-published and unverified pending independent confirmation of each named individual; (4) note that Altiva Extracts Inc.'s 2023 dissolution for non-compliance is a matter of public corporate-registry record and, while not itself evidence of wrongdoing, is a legitimate point to raise directly if considering a commercial relationship with any entity he directs.",
        tint=TINT_PALE)

    plain_subheading(doc, "Sources for this appendix")
    fieldberg_sources = [
        ("Other-thirdparty", "LinkedIn -- Danny Allen Fieldberg, International Development Director, Finn Lake Ltd", "https://ca.linkedin.com/in/danny-allen-fieldberg-a7a3736"),
        ("Other-thirdparty", "Federal Corporation -- Danny Fieldberg (Altiva Extracts Inc.)", "https://www.federalcorporation.ca/director/danny-fieldberg"),
        ("Other-thirdparty", "Federal Corporation -- Fieldberg Allen Danny (Perisseuma Inc.)", "https://federalcorporation.ca/director/fieldberg-allen-danny"),
        ("Other-thirdparty", "Canada Company Registry -- Altiva Extracts Inc.", "https://www.canadacompanyregistry.com/companies/altiva-extracts-inc/"),
        ("Other-thirdparty", "Innovation, Science and Economic Development Canada -- Altiva Extracts Inc. federal corporation details", "https://ised-isde.canada.ca/cc/lgcy/fdrlCrpDtls.html?corpId=11355066"),
        ("Co-controlled", "Perisseuma Inc. Canada -- About Us / Board of Directors", "https://www.perisseuma.ca/en/about-us/"),
        ("Co-controlled", "Finjake Global Ventures Ltd -- About / Fieldberg Farms Project", "https://www.finjake.com/about"),
        ("Other-thirdparty", "Calgary Herald -- \"The next canola: Alberta hemp farmers see bright future in wake of Cannabis Act\"", "https://calgaryherald.com/business/local-business/the-next-canola-alberta-hemp-farmers-see-bright-future-in-wake-of-cannabis-act"),
        ("Other-thirdparty", "daveberta.ca -- \"Some controversy with your candidate nomination update\" (lists Fieldberg as a Cypress-Medicine Hat PC nomination candidate)", "https://daveberta.ca/2015/03/alberta-election-controversy-nomination/"),
        ("Other-thirdparty", "X (Twitter) -- @DannyFieldberg profile", "https://x.com/DannyFieldberg"),
        ("Other-thirdparty", "Alberta Company Search -- M. Fieldberg Holdings Ltd", "https://albertacorporations.com/m-fieldberg-holdings-ltd"),
    ]
    fsrc_table = doc.add_table(rows=1, cols=2)
    fsrc_table.autofit = False
    fhdr = fsrc_table.rows[0]
    set_cell_background(fhdr.cells[0], NAVY_FILL_HEX)
    set_cell_background(fhdr.cells[1], NAVY_FILL_HEX)
    set_cell_margins(fhdr.cells[0]); set_cell_margins(fhdr.cells[1])
    fp = fhdr.cells[0].paragraphs[0]
    set_paragraph_spacing(fp, before=0, after=0)
    add_run(fp, "Sources", bold=True, color=WHITE, size=8)
    for ridx, (cat, label, url) in enumerate(fieldberg_sources):
        row = fsrc_table.add_row()
        tint = TINT_BLUE if ridx % 2 == 0 else TINT_PALE
        c0, c1 = row.cells[0], row.cells[1]
        set_cell_background(c0, tint); set_cell_background(c1, tint)
        set_cell_margins(c0); set_cell_margins(c1)
        p0 = c0.paragraphs[0]
        set_paragraph_spacing(p0, before=0, after=0)
        add_hyperlink(p0, url, f"[{cat}] {label}", color=BLUE_MID, size=8)
    set_table_borders_horizontal_only(fsrc_table)
    set_col_widths(fsrc_table, [6.56, 0.0])
    doc.add_paragraph().paragraph_format.space_after = Pt(4)

    add_page_break(doc)

    # APPENDIX C -- BACKGROUNDER: WILL MEAGHER / AVELON
    add_section_heading(doc, "C", "APPENDIX C: BACKGROUNDER -- WILL MEAGHER / AVELON", "What does the public record show about this named outreach contact and the avelon.ag site?")

    gold_bar_box(doc, "APPARENT IDENTITY -- UNRESOLVED",
        "No public source found by this report confirms the identity, employer, or credentials of a \"Will Meagher\" associated with the phone number +1 (845) 549-5302 or with Avelon/avelon.ag. The 845 area code covers New York's Hudson Valley (Orange, Rockland, Dutchess, Putnam, Ulster counties). A William Meagher is independently recorded as the registered agent/incorporator for at least four small New York domestic corporations -- Naturally Inc., Forward Payments Inc., Runwell Personal Computers Inc., and Planet Organic Inc. -- all filed at the same residential-style address, 270 Lower Road, Westtown, NY 10998, which is within the 845 area code region. No public record found ties that William Meagher to Avelon, ABSEZ, or Antigua and Barbuda by name, and this report cannot confirm whether he is the same person who made contact. A separate, distinct \"Will Meagher\" was found as a business-analyst/consulting-intern at Sellside Group, LLC in Grapevine, Texas -- a different geography and, on available evidence, an unrelated person. No named individual at all was found on avelon.ag itself: the site lists no leadership team, officers, or named staff anywhere across its Home, About, Incentives, Projects, or Contact pages.",
        tint=TINT_BLUE)

    plain_subheading(doc, "What is independently confirmed about Avelon / avelon.ag")
    avelon_rows = [
        ("Site content", "avelon.ag markets itself as the developer/reseller of \"the ABSEZ\" (Antigua & Barbuda Special Economic Zone), describing the zone as \"a flagship AVELON project\" spanning \"ten private islands and a vast peninsula.\" Its tagline is \"We Win Or We Learn.\" It lists 13 named projects for sale/development (Paradise Island, Water Spa Hotel, ABSEZ Central Five Star Hotel, Wave Kissed Coral Luxury Hotel, Crimson Mangroves Hidden Retreat, Caribbean Waterpark Hotel, Golf Villa Seaview Estates, The Sunshine Boutique Hotel, Super Hotel Luxury Casino, ABSEZ International Warehouse & Logistics Zone, ABSEZ International University, Seven Sands Beachfront Hotel, ABSEZ Research & Development Zone), none of which this report could corroborate as physically built or sold-out via any independent source."),
        ("No named leadership, anywhere", "The site's About, Contact, and homepage content contains zero named executives, directors, or staff; two client-testimonial quotes are attributed to \"Roland Smith, CEO of Global Ventures\" and \"Emily Chen, Director of Luxury Escapes\" -- generic-sounding names with no verifiable company found by this report for either \"Global Ventures\" or \"Luxury Escapes\" as described."),
        ("Contact mechanism", "The only contact path on avelon.ag is a generic web form (name, email, phone, \"Interested In\" dropdown spanning Investing, Citizenship By Investment, Casino, Financial Licensing, Biopharma, Cannabis, and 13 other categories, plus a free-text message field) -- not a named point of contact, office address, or phone number published anywhere on the site itself."),
        ("Relationship to the underlying zone", "As documented in the main body of this report (Section II, Finding 1-2), ABSEZ's actual statutory licensee of record is Yida International Investment Holdings Antigua Limited, restored by Statutory Instrument No. 10 of 2025 after a 2024 attempt by a different operator (SEZH) failed; no public record found by this report names Avelon, avelon.ag, or any \"Avelon\" corporate entity as a party to that licence, an authorized sales agent of the licensee, or a government-recognized developer distinct from Yida. Avelon's own self-description (\"a flagship AVELON project\") is not corroborated by any government, legal, or press source reviewed."),
        ("The literal domain traces to an unrelated Swiss metering firm", "A targeted ask_answer_engine query (Appendix A, Query 8) found that corporate registries tie the exact string \"Avelon AG\" to a Swiss company (UID CHE-102.283.631) in Freienbach, Canton of Schwyz, that develops and trades metering/software components -- a business with no apparent connection to Caribbean real estate, citizenship, or SEZ promotion. This does not establish who actually operates the Caribbean-marketing avelon.ag website; it is reported here as a naming coincidence this report could not resolve, not as the identity of the site's operator."),
        ("\"Avelon\" as a brand name is independently documented elsewhere as a confirmed scam", "The same query found that a differently-domained \"Avelon\" crypto-investment/mining platform (avelon.cc) is independently and extensively flagged as fraudulent by multiple scam-tracking sites and user reviews -- one concluding \"Avelon is an active and ongoing scam,\" another stating \"This site is a scam that is not involved in mining and uses its platform to steal funds from their clients.\" This is a different domain (.cc, not .ag) and a different business model (crypto mining, not SEZ real estate), and this report found no evidence the two are operated by the same party. It is reported here as a material naming-collision risk: a counterparty encountering \"Avelon\" attached to a Caribbean investment pitch cannot, from the name alone, distinguish it from a brand independently documented as fraudulent elsewhere."),
    ]
    default_table(doc, ["OBSERVATION", "WHAT IT SHOWS"], avelon_rows, [1.7, 5.28], bold_cols=1)

    gold_bar_box(doc, "GOVERNING COMMERCIAL TENSION",
        "The pattern documented across this appendix and Appendix A's Query 3 (and, in the reconciliation pass, Query 8) overlaps closely, point for point, with recognized red flags for overseas real-estate investment solicitation: outreach via an individually named phone contact rather than a licensed broker channel; a marketing site with no named, checkable leadership; hospitality/casino/villa product categories layered atop a tax-free jurisdictional pitch; no independent confirmation that the reselling entity (\"Avelon\") holds any formal, government-recognized relationship to the underlying statutory licensee (Yida); and a brand name that independently collides with a documented fraud operation at a different domain. None of this proves fraud or misrepresentation by Will Meagher or Avelon specifically -- this report found no named enforcement action, court record, or regulator warning naming either avelon.ag or a Will Meagher connected to it -- but it means a prospective counterparty cannot, from public evidence alone, distinguish a legitimate independent sales/referral arrangement from an unauthorized or misleading one.",
        tint=TINT_BLUE)

    gold_bar_box(doc, "INTERNAL VALIDATION NEEDED",
        "Before any further engagement with this contact: (1) ask directly, in writing, what formal written authorization Avelon/avelon.ag and \"Will Meagher\" hold from Yida International Investment Holdings Antigua Limited (the confirmed 2025 statutory licensee) or from the Antigua and Barbuda government to market, sell, or take deposits for any ABSEZ project; (2) independently confirm that authorization with the Antigua and Barbuda Ministry responsible for the zone, using a government contact number sourced independently -- not one supplied by Avelon or by the caller; (3) request the caller's full legal name, a callback number at a verifiable business address, and confirmation of which of the 13 listed avelon.ag projects (if any) have an actual government-issued construction/development permit, per Section IV's Negative Fit table; (4) never wire funds, provide identity documents, or sign reservation agreements before that independent confirmation is complete; (5) treat the absence of any named leadership on avelon.ag itself as a standing, unresolved verification gap, not an oversight to be waived; (6) independently verify, via the Swiss commercial register directly (not via a link supplied by the contact), whether the Freienbach \"Avelon AG\" metering firm has any actual relationship to avelon.ag, since this report's own research could not establish one either way; (7) treat the unrelated avelon.cc scam precedent as a reason for heightened scrutiny of the \"Avelon\" brand name specifically, not as evidence against avelon.ag itself.",
        tint=TINT_PALE)

    plain_subheading(doc, "Sources for this appendix")
    meagher_sources = [
        ("Co-controlled", "avelon.ag -- Home", "https://avelon.ag/"),
        ("Co-controlled", "avelon.ag -- About", "https://avelon.ag/about/"),
        ("Co-controlled", "avelon.ag -- Contact", "https://avelon.ag/contact/"),
        ("Other-thirdparty", "OpenGovNY -- Naturally Inc. (William Meagher, registered agent, 270 Lower Road, Westtown NY)", "https://opengovny.com/corporation/5132094"),
        ("Other-thirdparty", "OpenGovNY -- Forward Payments Inc. (C/O William B. Meagher, same address)", "https://opengovny.com/corporation/5421736"),
        ("Other-thirdparty", "New York Company Registry -- Runwell Personal Computers Inc. (William Meagher, CEO/registered agent)", "https://www.nycompanyregistry.com/companies/runwell-personal-computers-inc/"),
        ("Other-thirdparty", "New York Business Go -- Planet Organic Inc. (agent: William Meagher)", "https://www.newyorkbusinessgo.com/company/5225350/"),
        ("Other-thirdparty", "RocketReach -- Will Meagher, Sellside Group LLC, Grapevine, TX (a distinct, likely unrelated individual)", "https://rocketreach.co/will-meagher-email_660943144"),
        ("Other-thirdparty", "Bizapedia -- William Meagher profiles in New York (5 distinct individuals identified)", "https://www.bizapedia.com/people/new-york/william-meagher.html"),
        ("Other-thirdparty", "Moneyhouse -- Avelon AG, Freienbach, Switzerland (UID CHE-102.283.631; unrelated-business naming coincidence)", "https://www.moneyhouse.ch/en/company/avelon-ag-11474520261"),
        ("Other-thirdparty", "Valforex -- \"Avelon Review: Beware of Avelon.cc Crypto Scam\" (different domain; independently documented fraud operation sharing the \"Avelon\" brand name)", "https://www.valforex.com/avelon-review-beware-of-avelon-cc-crypto-scam/"),
        ("Other-thirdparty", "Scam Detector -- \"avelon.cc Reviews: Is this site a scam or legit?\"", "https://www.scam-detector.com/validator/avelon-cc-review/"),
    ]
    msrc_table = doc.add_table(rows=1, cols=2)
    msrc_table.autofit = False
    mhdr = msrc_table.rows[0]
    set_cell_background(mhdr.cells[0], NAVY_FILL_HEX)
    set_cell_background(mhdr.cells[1], NAVY_FILL_HEX)
    set_cell_margins(mhdr.cells[0]); set_cell_margins(mhdr.cells[1])
    mp = mhdr.cells[0].paragraphs[0]
    set_paragraph_spacing(mp, before=0, after=0)
    add_run(mp, "Sources", bold=True, color=WHITE, size=8)
    for ridx, (cat, label, url) in enumerate(meagher_sources):
        row = msrc_table.add_row()
        tint = TINT_BLUE if ridx % 2 == 0 else TINT_PALE
        c0, c1 = row.cells[0], row.cells[1]
        set_cell_background(c0, tint); set_cell_background(c1, tint)
        set_cell_margins(c0); set_cell_margins(c1)
        p0 = c0.paragraphs[0]
        set_paragraph_spacing(p0, before=0, after=0)
        add_hyperlink(p0, url, f"[{cat}] {label}", color=BLUE_MID, size=8)
    set_table_borders_horizontal_only(msrc_table)
    set_col_widths(msrc_table, [6.56, 0.0])
    doc.add_paragraph().paragraph_format.space_after = Pt(4)

    add_page_break(doc)

    # CLOSING CTA PAGE
    build_cta(doc)

    out_dir = os.path.dirname(os.path.abspath(__file__))
    docx_path = os.path.join(out_dir, "ABSEZ_Comprehensive_Outside-In_GTM_Perspective.docx")
    doc.save(docx_path)
    print(f"Saved: {docx_path}")


def build_cta(doc):
    table = doc.add_table(rows=2, cols=3)
    table.autofit = False
    r0, r1 = table.rows[0], table.rows[1]
    for c in r0.cells:
        set_cell_background(c, NAVY_FILL_HEX)
    for c in r1.cells:
        set_cell_background(c, NAVY_FILL_HEX)

    r0.cells[0].merge(r0.cells[2])
    set_cell_margins(r0.cells[0], top=10, start=8, bottom=4, end=8)
    p1 = r0.cells[0].paragraphs[0]
    set_paragraph_spacing(p1, before=0, after=2)
    add_run(p1, "CONTINUE THE CONVERSATION", bold=False, color=BLUE_LIGHT, size=9)
    p2 = r0.cells[0].add_paragraph()
    set_paragraph_spacing(p2, before=0, after=0)
    add_run(p2, "Let's pressure-test which of these findings most changes your technology-partnership decision.", bold=True, color=WHITE, size=10)

    c0, c1, c2 = r1.cells[0], r1.cells[1], r1.cells[2]
    set_cell_margins(c0, top=6, start=8, bottom=10, end=4)
    set_cell_margins(c1, top=6, start=4, bottom=10, end=4)
    set_cell_margins(c2, top=6, start=4, bottom=10, end=15)
    p = c0.paragraphs[0]
    add_run(p, ANALYST_EMAIL, bold=True, color=BLUE_LIGHT, size=8)
    p = c1.paragraphs[0]
    add_run(p, ANALYST_LINKEDIN, bold=True, color=BLUE_LIGHT, size=8)
    p = c2.paragraphs[0]
    p.alignment = WD_ALIGN_PARAGRAPH.RIGHT
    add_run(p, FIRM_FIRST, bold=True, color=WHITE, size=8)
    add_run(p, FIRM_REST, bold=True, color=GOLD, size=8)

    set_table_borders_none(table)
    set_col_widths(table, [2.19, 2.19, 2.18])


if __name__ == "__main__":
    main()
