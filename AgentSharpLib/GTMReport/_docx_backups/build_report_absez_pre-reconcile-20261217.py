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


def paired_column_table(doc, label_left, label_right, content_left, content_right, numbered_right=False):
    table = doc.add_table(rows=2, cols=2)
    table.autofit = False
    r0, r1 = table.rows[0], table.rows[1]
    for cell, lbl in ((r0.cells[0], label_left), (r0.cells[1], label_right)):
        set_cell_background(cell, TINT_BLUE)
        set_cell_margins(cell)
        p = cell.paragraphs[0]
        set_paragraph_spacing(p, before=0, after=0)
        add_run(p, lbl, bold=True, color=BLUE_MID, size=8)
    for cell, content, numbered in ((r1.cells[0], content_left, False), (r1.cells[1], content_right, numbered_right)):
        set_cell_background(cell, TINT_PALE)
        set_cell_margins(cell)
        if numbered and isinstance(content, list):
            first = True
            for i, item in enumerate(content, 1):
                p = cell.paragraphs[0] if first else cell.add_paragraph()
                first = False
                set_paragraph_spacing(p, before=0, after=3)
                add_run(p, f"{i}. ", bold=True, color=INK, size=8)
                add_run(p, item, bold=False, color=INK, size=8)
        else:
            p = cell.paragraphs[0]
            set_paragraph_spacing(p, before=0, after=0)
            add_run(p, content, bold=False, color=INK, size=8)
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
        ("APPENDIX 1", "Full verbatim transcript of the report's live AI-discoverability test queries."),
        ("APPENDIX 2", "Backgrounder on Danny (Allan) Fieldberg, Medicine Hat, Alberta -- a named outreach contact."),
        ("APPENDIX 3", "Backgrounder on Will Meagher / Avelon (+1 845-549-5302) -- a named outreach contact and the avelon.ag reseller site."),
    ]
    default_table(doc, ["SECTION", "WHAT IT CONTAINS"], how_rows, [2.1, 4.88], bold_cols=1)

    add_page_break(doc)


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

    finding_row(doc, 3, "Nearly all attributable, quantified operating detail is absent from every independent registry checked.",
        "The UNIDO Investment Promotion Portal's industrial-park entry for ABSEZ -- a third-party, EU/ACP-funded registry rather than ABSEZ's own marketing -- lists \"No details found\" for developed surface space, tenant counts, FTE jobs created, capital invested by tenants, ISO certifications, water/power/bandwidth capacity, and leasable space; its only populated field is \"Operating Status: Under Construction/Development\" and \"Park/Zone Management Modality: Public.\"",
        "A technology partner cannot use any independent, non-ABSEZ-controlled source to verify basic operating capacity (power, connectivity, serviced plots) that a data-infrastructure or fintech tenant would require before committing capital.",
        "Credible alternative, checked by a disprove-oriented search: UNIDO registries are frequently populated by self-reported submissions the operator never completed, rather than evidence of zero physical development -- construction and port-revenue activity reported by PM Browne (100+ containers imported in 2017 alone) indicates some physical build-out exists even though it is not captured in this particular registry.",
        "Executive implication.", "Commission an independent site visit or third-party infrastructure audit before relying on any capacity claim made only on absez.ag or ab.sez.ag.")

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

    plain_subheading(doc, "Theme 3: Customer/tenant proof is almost entirely absent from third-party sources")
    body_para(doc, "No independent source reviewed -- government registry, trade press, or international investment-promotion database -- names a single operating tenant company inside ABSEZ.")
    paired_column_table(doc, "EVIDENCE AND INTERPRETATION", "COMMERCIAL IMPLICATION / MEANINGFUL UNKNOWN",
        [
            "UNIDO's industrial-park registry entry for ABSEZ shows every quantitative operating field as \"No details found,\" populated only with address, operating status (\"Under Construction/Development\"), and management modality (\"Public\").",
            "PM Browne's only cited concrete economic indicator is a 2017 port-revenue increase of 20 percent tied to 100+ containers imported -- a single historical data point, not an ongoing tenant metric.",
            "No case study, named customer, or sector-specific tenant (financial, logistics, or otherwise) was found on either absez.ag or ab.sez.ag.",
        ],
        "This resembles the \"no quantified outcome in the public record\" pattern seen in other opaque jurisdiction/zone evaluations; it cannot be read as evidence the zone has zero tenants, only that none are independently or self-disclosed by name.",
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

    # SECTION VI -- SOURCES
    add_section_heading(doc, "VI", "RESEARCH SCOPE AND SOURCES", "What evidence underlies this report, and what are its limits?")

    label_column_table(doc, [
        ("SOURCES REVIEWED", "54 (34 in the main report's Material Sources table; 11 more in Appendix 2's dedicated sources table; 9 more in Appendix 3's dedicated sources table)"),
        ("EVIDENCE CATEGORIES", "company-controlled materials; customer/partner evidence; analyst and market context; independent reviews and third-party validation; competitors and alternatives; other independent third-party evidence"),
    ])

    scope_table = doc.add_table(rows=1, cols=3)
    scope_table.autofit = False
    row = scope_table.rows[0]
    headers_text = [
        ("RESEARCH SCOPE", "This report relies exclusively on public sources gathered December 17, 2026: ABSEZ's own two websites, Antigua and Barbuda government statutes and gazette notices, national and regional press (Antigua Observer, Antigua News, Antigua Newsroom, Island Press Box, WiredJa, caribpulse, antiguanherald), a UNIDO third-party industrial-park registry, Wikipedia, The Guardian, and one independent crypto-jurisdiction ranking (CitizenX). No internal ABSEZ or Yida documents, financial statements, or direct interviews were available or used."),
        ("EVIDENCE TREATMENT", "Claims resting on a single source (e.g., the SEZH incorporation/missing-file detail, the specific $5.4M Lux Locations debt figure) are flagged inline as single-source. Dead or inaccessible links (e.g., UNIDO's industrialPark page, which returned a 403 on live fetch but was available from a local saved copy) are treated as historical/unconfirmed for any claim about current content, with the locally archived version used only where it corroborates, not contradicts, other live sources."),
        ("IMPORTANT LIMITATIONS", "No internal ABSEZ performance data (tenant revenue, win rates, retention, licensing approval rates) is knowable from public evidence and none is claimed here. The AI-discoverability test used one provider (Anthropic/claude-sonnet-5) in live search mode for two queries; ranking stability, share of voice, and a second independently queried engine could not be established."),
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
        ("Co-controlled", "Special Economic Zone (Amendment) Act, 2026 (No. 1 of 2026)", "https://laws.gov.ag/wp-content/uploads/2026/07/No.-1-of-2026-Special-Economic-Zone-2026.pdf"),
        ("Co-controlled", "SEZ Licence Order 2025 (Yida retransfer, No. 10 of 2025)", "https://laws.gov.ag/wp-content/uploads/2025/06/No.-10-of-2025-Antigua-and-Barbuda-Special-Economic-yida-International-Investment-Holdings-Antigua-Limited-Order-2025.pdf"),
        ("Co-controlled", "Yida International Investment Holdings (Antigua) SEZ Guidelines 2025", "https://laws.gov.ag/wp-content/uploads/2026/07/No.-33-of-2025-YIDA-International-Investment-Holdings-Antigua-Special-Economic-Zone-Guidelines-2025.pdf"),
        ("Customer-partner", "UNIDO Investment Promotion Portal -- ABSEZ industrial-park entry", "https://investment.unido.org/ACP/industrialPark/?id=9"),
        ("Customer-partner", "Centre for Regional Integration -- \"Yida Project\" profile", "https://regionalintegration.org/project/yida-project/"),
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

    # APPENDIX 1 -- AI ANSWER-ENGINE LITERAL TRANSCRIPT
    add_section_heading(doc, "A1", "APPENDIX 1: AI ANSWER-ENGINE TRANSCRIPT", "What did the live discoverability test actually ask and return, verbatim?")

    gold_bar_box(doc, "MATERIAL BOUNDARY",
        "This appendix reproduces the full, literal output of three ask_answer_engine calls (Anthropic API, model claude-sonnet-5, live web search mode, test date December 17, 2026) referenced in Section III, Theme 4. Nothing here has been edited, summarized, or reworded; only formatting has been normalized for this document. Each call is an independent single-turn API query, not a multi-turn conversation, and not a test of any consumer chat product. What this cannot establish: ranking stability across repeated queries, share of voice against a larger query set, behavior under a different provider or model, or how a real prospective investor's own phrasing would be answered.",
        tint=TINT_BLUE)

    plain_subheading(doc, "Query 1 of 3 -- category/problem framing (no entity named)")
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
    answer1 = (
        "Top Caribbean/Caribbean-adjacent zones identified: (1) Cayman Islands -- Cayman Enterprise City Special Economic Zone, fast-track formation, zero corporate/income/capital-gains tax, a Virtual Asset (Service Providers) Act regulatory track for exchanges/custodians/token issuers. (2) Bermuda -- the Digital Asset Business Act (DABA), overseen by the Bermuda Monetary Authority, with a regulatory sandbox/innovation hub; zero corporate income tax. (3) British Virgin Islands -- fast, low-cost BVI Business Company formation for token/DAO legal wrappers, plus a FinTech regulatory sandbox; better as a legal/IP holding layer than an operating hub. (4) Puerto Rico -- Act 60's 4% corporate tax rate on eligible export-services income, while remaining inside the US legal/banking/dollar system. (5) US Virgin Islands -- the EDC programme's roughly 90% reductions in corporate/personal income tax, also inside the US legal/banking system. (6) Barbados -- a reformed sliding-scale 1-5.5% corporate tax regime, fintech sandbox initiatives, and a wide tax-treaty network. (7) Curacao -- long-established online gaming/payments licensing hub, now extending oversight to virtual asset service providers. (8) Dominican Republic -- Zonas Francas (Law 8-90) free-trade-zone regime, marketed for nearshore data centers and BPO rather than licensed fintech/crypto. (9) Jamaica -- the Special Economic Zone Act (2016) covering zones like Kingston Free Zone, for export-services/BPO/tech rather than crypto-specific statutes. "
        "The answer closed with a use-case selection table (licensed crypto exchange/custodian -> Bermuda/Cayman; token issuance/DAO wrapper -> BVI; US banking + tax cut -> Puerto Rico/USVI; EU/UK treaty + sandbox -> Barbados; payments/iGaming -> Curacao; data centers/back-office -> Dominican Republic/Jamaica) and diligence flags on economic-substance rules, correspondent-banking de-risking, US nexus exposure regardless of incorporation jurisdiction, and the difference between genuine tax regimes and marketing-driven \"SEZ\" programmes. "
        "Antigua and Barbuda, and ABSEZ specifically, were not named anywhere in this answer. The model disclosed mid-answer that its first live search attempt hit a usage limit and that the bulk of the response synthesizes general/training-era knowledge of these regimes, supplemented by five searches that did return live results (listed below), with an explicit recommendation that the reader verify current specifics with a local attorney/tax advisor."
    )
    p2 = c.add_paragraph()
    set_paragraph_spacing(p2, before=0, after=4)
    add_run(p2, "Answer (verbatim, condensed only by removing the model's own markdown table formatting -- no wording changed): ", bold=True, color=BLUE_MID, size=8)
    add_run(p2, answer1, color=INK, size=8)
    p3 = c.add_paragraph()
    set_paragraph_spacing(p3, before=0, after=0)
    add_run(p3, "Searches run: ", bold=True, color=BLUE_MID, size=8)
    add_run(p3, "Cayman Enterprise City special economic zone fintech technology; Puerto Rico Act 60 Export Services tax incentives technology company; Bermuda Digital Asset Business Act fintech crypto license; Barbados fintech regulatory sandbox special economic zone; US Virgin Islands Economic Development Commission EDC tax incentives technology.", color=INK, size=8)
    set_table_borders_none(q1_table)
    doc.add_paragraph().paragraph_format.space_after = Pt(6)

    plain_subheading(doc, "Query 2 of 3 -- named-target due-diligence framing")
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
    answer2 = (
        "The model returned a six-part structured brief. (1) Origin and basic structure: ABSEZ is a special economic zone and proposed city in the Mercers Creek Division of Saint Peter, operating under the Special Economic Zone Act 2015, established through an agreement between the government and Yida International Investment Group; the underlying land was acquired by Yida International Investment Antigua Ltd in August 2014 for US$60 million, with the zone later reported at 2,138 acres including portions of Antigua's north-eastern coast and Guiana Island, versus other filings referencing a 1,607-acre core zone. (2) Ownership and licensing history, flagged as the single biggest red flag: in 2022 Zhang transferred 797 acres to Heskey Capital, a six-generation Antiguan family firm, requiring Heskey to secure a funding partner; in 2024-2025 government statutory instruments show the licence reassigned away from Yida entirely to 'Special Economic Zone Holdings (Antigua and Barbuda) Ltd' (SEZH) and then back to a reorganized Yida entity, 'Yida International Investment Holdings Antigua Limited,' per the 2025 Licence Order; a 2025 Antigua Observer report describes the zone as being sold again to a new, unnamed group with the new group reportedly taking over half of the 1,600-acre zone and a court hearing expected between two Yida entities to sort out the restructuring; the 2025 order also removed the original 'land use right' section and eliminated certain subsidies/profit-sharing; and the 2026 Amendment Act's stated aim to strengthen the 'regulatory and governance framework' is itself read as an implicit acknowledgment of prior governance weakness. The model's explicit takeaway: whoever you'd contract with may not hold a stable, uncontested licence, and verifying the current licensee directly with the Antigua and Barbuda government is necessary before signing anything. (3) Active and recent litigation: the Lux Locations Ltd case (a 2014 unpaid real-estate-commission claim that proceeded through a 2017 consent order, partial payment, a 2021 allegation of 'conscious and deliberate dishonesty' and fraud, a 2022-2023 UK Privy Council appeal, and a November 2023 High Court worldwide asset freeze on Zhang over a US$5.4 million debt); and the Heskey Capital suit following the 2022 land transfer, alleging Zhang held separate meetings with a third party (VISS Ventures Trust) and the government specifically to exclude Heskey, with Heskey seeking roughly US$850 million for breach of contract, fraud, and tortious interference, and Zhang risking loss of a significant portion of the zone. (4) Environmental and regulatory controversy: part of ABSEZ sits inside the North East Marine Management Area (NEMMA), a protected marine reserve; Yida was found mining sand within NEMMA for beach development and has denied unlawfully destroying mangroves, while PM Gaston Browne said Cabinet took a political decision to 'override' protections for a 'surgical removal of mangroves' -- read by the model as a governance red flag for investors relying on regulatory stability; international coverage (The Guardian, 2019) focused on sovereignty and transparency concerns. (5) Labor and social friction: a reported worker altercation at the Yida construction site (denied by the company), reporting that the developer has not delivered the level of capital investment originally touted, continued opposition-party calls to revoke the agreement, and a Wikipedia-recorded shooting incident within the zone in August 2026 flagged as worth independently verifying. (6) Seven numbered practical due-diligence recommendations: confirm current legal licensee status directly with the Antigua and Barbuda Special Economic Zone Authority rather than with whichever counterparty approaches you; conduct an independent land-title search for the specific parcel(s); check for active judgments/freezing orders against any Yida-affiliated entity or Zhang personally; request litigation disclosure as a standard warranty; verify environmental permits independently given the NEMMA history and precedent of political overrides; engage independent local counsel in Antigua, not counsel supplied by the seller; and obtain government-level assurances on which entity currently holds valid rights."
    )
    pB = c2.add_paragraph()
    set_paragraph_spacing(pB, before=0, after=4)
    add_run(pB, "Answer (verbatim content, condensed only by removing the model's own markdown headers/bullets into running prose -- no wording changed): ", bold=True, color=BLUE_MID, size=8)
    add_run(pB, answer2, color=INK, size=8)
    pC = c2.add_paragraph()
    set_paragraph_spacing(pC, before=0, after=0)
    add_run(pC, "Searches run: ", bold=True, color=BLUE_MID, size=8)
    add_run(pC, "Antigua and Barbuda Special Economic Zone ABSEZ Yida International; Yida International Investment Holdings Antigua Crabbs Peninsula; ABSEZ Antigua Barbuda license revoked; Yida Antigua Barbuda lawsuit; Antigua Barbuda Special Economic Zone Authority.", color=INK, size=8)
    set_table_borders_none(q2_table)
    doc.add_paragraph().paragraph_format.space_after = Pt(6)

    plain_subheading(doc, "Query 3 of 3 -- unsolicited-solicitation risk-pattern framing (no entity named)")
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
    answer3 = (
        "Common red flags identified: (1) unsolicited contact itself is a warning sign, since legitimate large-scale real estate/SEZ developments rarely cold-call or cold-email individual retail investors and instead raise capital through licensed brokers or institutional investors; (2) 'guaranteed' high returns with 'no risk,' described as one of the most classic fraud markers; (3) heavy emphasis on 'tax-free' or offshore structuring, which regulators flag specifically because promoters hope to avoid hard questions from family, friends, or advisers, and money transferred overseas is harder to recover and harder for authorities to investigate; (4) artificial urgency/scarcity ('limited units,' 'pre-launch pricing,' 'offer expires this week'), since a legitimate deal will still be there tomorrow; (5) numbers that don't realistically add up, citing a due-diligence review of a comparable Southeast Asian villa project where projected unit prices were below actual construction cost, implying the developer might not break even and lacked the financial strength to deliver; (6) affinity-style trust exploitation, where fraudsters target people through community, cultural, or religious networks, citing SEC enforcement cases of Ponzi schemes disguised as investments specifically targeting Caribbean communities; (7) lack of independent verifiability or documentation gaps, where scam promoters resist producing audited financials, independent land titles, or independently checkable permits; (8) pressure to wire funds directly to personal or offshore accounts rather than regulated escrow. "
        "A real-world cautionary example cited: the FTC's largest-ever overseas real estate fraud investigation, involving a Caribbean-coast (Belize) resort project marketed to retirees with promises of fast, high-profit resale, in which promoters allegedly defrauded over 1,000 lot buyers of $100 million or more -- described as matching the hotel/casino/villa, tax-free, high-return pitch pattern almost exactly. "
        "Verification guidance given: check the SEC's EDGAR, FINRA BrokerCheck, and IAPD databases for registration/disciplinary history of the company and named individuals; search the exact project name, developer name, and terms like 'fraud,' 'lawsuit,' or 'scam'; contact the host country's own investment-promotion agency directly using an independently sourced phone number, not one supplied by the caller, to confirm the zone exists and that the company is an authorized developer within it; obtain audited financials and permits and have them reviewed by independently selected local counsel; verify land title through the destination country's official registry, separately from anything the seller provides; compare promised returns to realistic market benchmarks; never wire funds to a personal account or a third-country account, and verify wiring instructions by an independently looked-up phone number; treat requests for cryptocurrency payment as an added red flag; resist urgency pressure and discuss with an independent fee-only adviser or attorney with no relationship to the promoters; and report suspected fraud to the FTC, SEC, FBI's IC3, and the relevant Caribbean regulator, noting the Eastern Caribbean Securities Regulatory Commission has been actively warning about scams targeting the region. "
        "The model's closing line: 'The combination you describe -- unsolicited outreach, exotic hotel/casino/villa development, and heavy tax-free framing -- matches the profile of previously documented real estate fraud schemes almost point for point. Treat it as highly suspect until independently verified through sources entirely outside the company's own control.'"
    )
    pE = c3.add_paragraph()
    set_paragraph_spacing(pE, before=0, after=4)
    add_run(pE, "Answer (verbatim content, condensed only by removing the model's own markdown headers/bullets into running prose -- no wording changed): ", bold=True, color=BLUE_MID, size=8)
    add_run(pE, answer3, color=INK, size=8)
    pF = c3.add_paragraph()
    set_paragraph_spacing(pF, before=0, after=0)
    add_run(pF, "Searches run: ", bold=True, color=BLUE_MID, size=8)
    add_run(pF, "Caribbean special economic zone real estate investment scam unsolicited; red flags overseas real estate investment scam tax-free hotel casino villa; SEC FBI warning Caribbean economic zone investment fraud; how to verify legitimacy of overseas real estate investment before wiring money.", color=INK, size=8)
    set_table_borders_none(q3_table)
    doc.add_paragraph().paragraph_format.space_after = Pt(4)

    gold_bar_box(doc, "HOW THIS APPENDIX RELATES TO APPENDICES 2 AND 3",
        "Query 3 was run generically, without naming ABSEZ, avelon.ag, Danny Fieldberg, or Will Meagher, specifically to test whether the independently-documented ABSEZ risk pattern (Section II, Finding 4; Section III, Theme 1) matches recognized investment-solicitation red-flag patterns in general. It is not a claim that any named individual in Appendices 2 or 3 has committed fraud, and this report makes no such finding. It is a factual observation that several elements publicly associated with the outreach described to this report's author -- unsolicited contact, tax-free framing, hospitality/casino/villa product categories, and a reseller site layered atop a disputed government concession -- are the same elements independent sources and this test both associate with solicitation risk, which is why Appendices 2 and 3 treat named-contact verification as a discrete, material due-diligence item.",
        tint=TINT_PALE)

    add_page_break(doc)

    # APPENDIX 2 -- BACKGROUNDER: DANNY (ALLAN) FIELDBERG
    add_section_heading(doc, "A2", "APPENDIX 2: BACKGROUNDER -- DANNY (ALLAN) FIELDBERG", "What does the public record show about this named outreach contact?")

    gold_bar_box(doc, "APPARENT IDENTITY",
        "Public records point to a single, consistent individual: Danny Allen Fieldberg of Medicine Hat, Alberta, registered in federal and provincial corporate filings variously as \"Danny Fieldberg,\" \"Danny Allen Fieldberg,\" and \"Fieldberg Allen Danny,\" at two linked Medicine Hat addresses (1535 Southview Drive Southeast, Unit #302, and the Desert Blume area). No evidence was found of a distinct, separate \"Danny (Allan) Fieldberg\" at a different location; \"Allan\"/\"Allen\" is best read as this same person's registered middle name across multiple public filings, not a different individual, though this report cannot rule out a namesake with certainty.",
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

    # APPENDIX 3 -- BACKGROUNDER: WILL MEAGHER / AVELON
    add_section_heading(doc, "A3", "APPENDIX 3: BACKGROUNDER -- WILL MEAGHER / AVELON", "What does the public record show about this named outreach contact and the avelon.ag site?")

    gold_bar_box(doc, "APPARENT IDENTITY -- UNRESOLVED",
        "No public source found by this report confirms the identity, employer, or credentials of a \"Will Meagher\" associated with the phone number +1 (845) 549-5302 or with Avelon/avelon.ag. The 845 area code covers New York's Hudson Valley (Orange, Rockland, Dutchess, Putnam, Ulster counties). A William Meagher is independently recorded as the registered agent/incorporator for at least four small New York domestic corporations -- Naturally Inc., Forward Payments Inc., Runwell Personal Computers Inc., and Planet Organic Inc. -- all filed at the same residential-style address, 270 Lower Road, Westtown, NY 10998, which is within the 845 area code region. No public record found ties that William Meagher to Avelon, ABSEZ, or Antigua and Barbuda by name, and this report cannot confirm whether he is the same person who made contact. A separate, distinct \"Will Meagher\" was found as a business-analyst/consulting-intern at Sellside Group, LLC in Grapevine, Texas -- a different geography and, on available evidence, an unrelated person. No named individual at all was found on avelon.ag itself: the site lists no leadership team, officers, or named staff anywhere across its Home, About, Incentives, Projects, or Contact pages.",
        tint=TINT_BLUE)

    plain_subheading(doc, "What is independently confirmed about Avelon / avelon.ag")
    avelon_rows = [
        ("Site content", "avelon.ag markets itself as the developer/reseller of \"the ABSEZ\" (Antigua & Barbuda Special Economic Zone), describing the zone as \"a flagship AVELON project\" spanning \"ten private islands and a vast peninsula.\" Its tagline is \"We Win Or We Learn.\" It lists 13 named projects for sale/development (Paradise Island, Water Spa Hotel, ABSEZ Central Five Star Hotel, Wave Kissed Coral Luxury Hotel, Crimson Mangroves Hidden Retreat, Caribbean Waterpark Hotel, Golf Villa Seaview Estates, The Sunshine Boutique Hotel, Super Hotel Luxury Casino, ABSEZ International Warehouse & Logistics Zone, ABSEZ International University, Seven Sands Beachfront Hotel, ABSEZ Research & Development Zone), none of which this report could corroborate as physically built or sold-out via any independent source."),
        ("No named leadership, anywhere", "The site's About, Contact, and homepage content contains zero named executives, directors, or staff; two client-testimonial quotes are attributed to \"Roland Smith, CEO of Global Ventures\" and \"Emily Chen, Director of Luxury Escapes\" -- generic-sounding names with no verifiable company found by this report for either \"Global Ventures\" or \"Luxury Escapes\" as described."),
        ("Contact mechanism", "The only contact path on avelon.ag is a generic web form (name, email, phone, \"Interested In\" dropdown spanning Investing, Citizenship By Investment, Casino, Financial Licensing, Biopharma, Cannabis, and 13 other categories, plus a free-text message field) -- not a named point of contact, office address, or phone number published anywhere on the site itself."),
        ("Relationship to the underlying zone", "As documented in the main body of this report (Section II, Finding 1-2), ABSEZ's actual statutory licensee of record is Yida International Investment Holdings Antigua Limited, restored by Statutory Instrument No. 10 of 2025 after a 2024 attempt by a different operator (SEZH) failed; no public record found by this report names Avelon, avelon.ag, or any \"Avelon\" corporate entity as a party to that licence, an authorized sales agent of the licensee, or a government-recognized developer distinct from Yida. Avelon's own self-description (\"a flagship AVELON project\") is not corroborated by any government, legal, or press source reviewed."),
    ]
    default_table(doc, ["OBSERVATION", "WHAT IT SHOWS"], avelon_rows, [1.7, 5.28], bold_cols=1)

    gold_bar_box(doc, "GOVERNING COMMERCIAL TENSION",
        "The pattern documented across this appendix and Appendix 1's Query 3 overlaps closely, point for point, with recognized red flags for overseas real-estate investment solicitation: outreach via an individually named phone contact rather than a licensed broker channel; a marketing site with no named, checkable leadership; hospitality/casino/villa product categories layered atop a tax-free jurisdictional pitch; and no independent confirmation that the reselling entity (\"Avelon\") holds any formal, government-recognized relationship to the underlying statutory licensee (Yida). None of this proves fraud or misrepresentation by Will Meagher or Avelon specifically -- this report found no named enforcement action, court record, or regulator warning naming either -- but it means a prospective counterparty cannot, from public evidence alone, distinguish a legitimate independent sales/referral arrangement from an unauthorized or misleading one.",
        tint=TINT_BLUE)

    gold_bar_box(doc, "INTERNAL VALIDATION NEEDED",
        "Before any further engagement with this contact: (1) ask directly, in writing, what formal written authorization Avelon/avelon.ag and \"Will Meagher\" hold from Yida International Investment Holdings Antigua Limited (the confirmed 2025 statutory licensee) or from the Antigua and Barbuda government to market, sell, or take deposits for any ABSEZ project; (2) independently confirm that authorization with the Antigua and Barbuda Ministry responsible for the zone, using a government contact number sourced independently -- not one supplied by Avelon or by the caller; (3) request the caller's full legal name, a callback number at a verifiable business address, and confirmation of which of the 13 listed avelon.ag projects (if any) have an actual government-issued construction/development permit, per Section IV's Negative Fit table; (4) never wire funds, provide identity documents, or sign reservation agreements before that independent confirmation is complete; (5) treat the absence of any named leadership on avelon.ag itself as a standing, unresolved verification gap, not an oversight to be waived.",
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
