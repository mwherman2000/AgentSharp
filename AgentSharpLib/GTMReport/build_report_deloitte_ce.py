#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""
Builds the "Deloitte CE, Prague, Czechia" Comprehensive Outside-In GTM
Perspective report (fresh edition, December 4, 2026) as a fully-styled
.docx, reusing the Consort executive-publication-series template
established in build_report.py and prior editions in this series.

SCOPE NOTE: Deloitte CE (Deloitte Central Europe) is a regional member-firm
organization of the global Deloitte network, not a single standalone
company. This report treats Deloitte CE's Czech/Slovak-facing public
presence (the cz-sk Deloitte site, Prague headquarters, and related public
record) as the "company" under outside-in review, consistent with how this
series has adapted its framework to non-standard subjects before.

NOTE ON PRIOR ARTIFACTS: A prior build script and rendered report for this
same target were found in the working directory. Per explicit instruction
from the requester, these were NOT used as research input, as a
reconciliation baseline, or as a source of claims -- this edition was
built from independently gathered public evidence dated December 4, 2026.
See Section VI, "Changes Since Prior Edition," for how this is handled.
"""
import docx
from docx import Document
from docx.shared import Pt, Inches, RGBColor
from docx.enum.text import WD_ALIGN_PARAGRAPH
from docx.enum.table import WD_TABLE_ALIGNMENT
from docx.oxml.ns import qn
from docx.oxml import OxmlElement
import os

# ---------------------------------------------------------------------------
# COLOR PALETTE (exact hex from spec)
# ---------------------------------------------------------------------------
NAVY_TEXT   = RGBColor(0x10, 0x2A, 0x43)
NAVY_FILL   = RGBColor(0x07, 0x1F, 0x4D)
GOLD        = RGBColor(0xD8, 0xA5, 0x42)
BLUE_MID    = RGBColor(0x3C, 0x78, 0xA8)
BLUE_LIGHT  = RGBColor(0x78, 0xA9, 0xCC)
INK         = RGBColor(0x11, 0x11, 0x11)
TINT_BLUE   = "E8F1F7"
TINT_PALE   = "F4F6F7"
BORDER_HEX  = "C6D9E5"
GREY        = RGBColor(0x68, 0x76, 0x81)
WHITE       = RGBColor(0xFF, 0xFF, 0xFF)

NAVY_FILL_HEX = "071F4D"
GOLD_HEX      = "D8A542"
BLUE_MID_HEX  = "3C78A8"

FONT = "Arial"

# ---------------------------------------------------------------------------
# LOW-LEVEL HELPERS
# ---------------------------------------------------------------------------

def set_run(run, text, size=8, color=INK, bold=False, font=FONT):
    run.text = text
    run.font.name = font
    run.font.size = Pt(size)
    run.font.color.rgb = color
    run.font.bold = bold
    run.font.italic = False
    rPr = run._element.get_or_add_rPr()
    rFonts = rPr.find(qn('w:rFonts'))
    if rFonts is None:
        rFonts = OxmlElement('w:rFonts')
        rPr.append(rFonts)
    rFonts.set(qn('w:ascii'), font)
    rFonts.set(qn('w:hAnsi'), font)
    rFonts.set(qn('w:cs'), font)
    return run


def add_run(paragraph, text, size=8, color=INK, bold=False, font=FONT):
    r = paragraph.add_run()
    set_run(r, text, size, color, bold, font)
    return r


def new_paragraph(container, align=None, space_before=0, space_after=0,
                   line_spacing=None, keep_with_next=False):
    p = container.add_paragraph()
    pf = p.paragraph_format
    if align is not None:
        pf.alignment = align
    pf.space_before = Pt(space_before)
    pf.space_after = Pt(space_after)
    if line_spacing is not None:
        pf.line_spacing = line_spacing
    pf.keep_with_next = keep_with_next
    # Free-standing body paragraphs (this function is only ever called for
    # paragraphs added directly to the document body, never inside a table
    # cell) otherwise wrap at the section's true full text width, which is
    # wider than CONTENT_WIDTH -- the width every box/table in the document
    # is built at. That mismatch reads as an oversized right margin on plain
    # paragraph text compared to the boxes and rules around it. Pull the
    # wrap point in by that same measured difference so body text right-
    # aligns with every box's right edge. BODY_RIGHT_INDENT_PT is defined
    # once CONTENT_WIDTH and the section margins are set, further down this
    # script, but resolved here only at call time (after that point).
    try:
        pf.right_indent = Pt(BODY_RIGHT_INDENT_PT)
    except NameError:
        pass
    return p


def shade_cell(cell, hex_color):
    tcPr = cell._tc.get_or_add_tcPr()
    shd = OxmlElement('w:shd')
    shd.set(qn('w:val'), 'clear')
    shd.set(qn('w:color'), 'auto')
    shd.set(qn('w:fill'), hex_color)
    tcPr.append(shd)


def set_cell_margins(cell, top=4, bottom=4, left=4, right=4):
    tcPr = cell._tc.get_or_add_tcPr()
    mar = OxmlElement('w:tcMar')
    for side, val in (('top', top), ('bottom', bottom), ('start', left), ('end', right)):
        node = OxmlElement(f'w:{side}')
        node.set(qn('w:w'), str(int(val * 20)))
        node.set(qn('w:type'), 'dxa')
        mar.append(node)
    tcPr.append(mar)


def set_cell_vertical_alignment(cell, val='top'):
    tcPr = cell._tc.get_or_add_tcPr()
    va = OxmlElement('w:vAlign')
    va.set(qn('w:val'), val)
    tcPr.append(va)


def set_cell_border(cell, top=None, bottom=None, left=None, right=None):
    tcPr = cell._tc.get_or_add_tcPr()
    tcBorders = tcPr.find(qn('w:tcBorders'))
    if tcBorders is None:
        tcBorders = OxmlElement('w:tcBorders')
        tcPr.append(tcBorders)
    sides = {'top': top, 'bottom': bottom, 'start': left, 'end': right}
    for side, spec in sides.items():
        el = tcBorders.find(qn(f'w:{side}'))
        if el is None:
            el = OxmlElement(f'w:{side}')
            tcBorders.append(el)
        if spec is None:
            el.set(qn('w:val'), 'nil')
        else:
            el.set(qn('w:val'), spec.get('val', 'single'))
            el.set(qn('w:sz'), str(spec.get('sz', 4)))
            el.set(qn('w:space'), '0')
            el.set(qn('w:color'), spec.get('color', BORDER_HEX))


def clear_table_borders(table):
    for row in table.rows:
        for cell in row.cells:
            set_cell_border(cell, top=None, bottom=None, left=None, right=None)


def set_table_horizontal_borders(table, color=BORDER_HEX, sz=4):
    for i, row in enumerate(table.rows):
        for cell in row.cells:
            top = {'sz': sz, 'color': color}
            bottom = {'sz': sz, 'color': color}
            set_cell_border(cell, top=top, bottom=bottom, left=None, right=None)


def set_col_widths(table, widths_in):
    table.autofit = False
    table.allow_autofit = False
    for row in table.rows:
        for idx, cell in enumerate(row.cells):
            cell.width = Inches(widths_in[idx])
    tbl = table._tbl
    grid = tbl.find(qn('w:tblGrid'))
    if grid is not None:
        gridcols = grid.findall(qn('w:gridCol'))
        for idx, gc in enumerate(gridcols):
            if idx < len(widths_in):
                gc.set(qn('w:w'), str(int(widths_in[idx] * 1440)))


def set_row_height_exact(row, pts):
    trPr = row._tr.get_or_add_trPr()
    trHeight = OxmlElement('w:trHeight')
    trHeight.set(qn('w:val'), str(int(pts * 20)))
    trHeight.set(qn('w:hRule'), 'exact')
    trPr.append(trHeight)


def set_row_height_atleast(row, pts):
    """Like set_row_height_exact, but uses hRule='atLeast' so the row grows
    to fit its content instead of clipping it when text wraps to more lines
    than the nominal height anticipated -- the fix for rows holding
    variable-length text (e.g. the CTA band's invitational sentence)."""
    trPr = row._tr.get_or_add_trPr()
    trHeight = OxmlElement('w:trHeight')
    trHeight.set(qn('w:val'), str(int(pts * 20)))
    trHeight.set(qn('w:hRule'), 'atLeast')
    trPr.append(trHeight)


def disable_row_split(row):
    trPr = row._tr.get_or_add_trPr()
    cantSplit = OxmlElement('w:cantSplit')
    trPr.append(cantSplit)


def set_table_keep_together(table):
    for row in table.rows:
        disable_row_split(row)


def add_hyperlink(paragraph, url, text, size=8, color=BLUE_MID, bold=False, underline=True):
    part = paragraph.part
    r_id = part.relate_to(
        url, docx.opc.constants.RELATIONSHIP_TYPE.HYPERLINK, is_external=True
    )
    hyperlink = OxmlElement('w:hyperlink')
    hyperlink.set(qn('r:id'), r_id)
    new_run = OxmlElement('w:r')
    rPr = OxmlElement('w:rPr')
    rFonts = OxmlElement('w:rFonts')
    rFonts.set(qn('w:ascii'), FONT)
    rFonts.set(qn('w:hAnsi'), FONT)
    rPr.append(rFonts)
    sz = OxmlElement('w:sz')
    sz.set(qn('w:val'), str(int(size * 2)))
    rPr.append(sz)
    color_el = OxmlElement('w:color')
    color_el.set(qn('w:val'), '%02X%02X%02X' % (color[0], color[1], color[2]))
    rPr.append(color_el)
    if bold:
        rPr.append(OxmlElement('w:b'))
    if underline:
        u = OxmlElement('w:u')
        u.set(qn('w:val'), 'single')
        rPr.append(u)
    new_run.append(rPr)
    t = OxmlElement('w:t')
    t.text = text
    t.set(qn('xml:space'), 'preserve')
    new_run.append(t)
    hyperlink.append(new_run)
    paragraph._p.append(hyperlink)
    return hyperlink


def add_page_field(paragraph, size=8.5, color=INK, bold=False):
    run = paragraph.add_run()
    set_run(run, "", size, color, bold)
    fld = OxmlElement('w:fldSimple')
    fld.set(qn('w:instr'), 'PAGE')
    r = OxmlElement('w:r')
    rPr = OxmlElement('w:rPr')
    rFonts = OxmlElement('w:rFonts')
    rFonts.set(qn('w:ascii'), FONT)
    rFonts.set(qn('w:hAnsi'), FONT)
    rPr.append(rFonts)
    sz = OxmlElement('w:sz')
    sz.set(qn('w:val'), str(int(size * 2)))
    rPr.append(sz)
    color_el = OxmlElement('w:color')
    color_el.set(qn('w:val'), '%02X%02X%02X' % (color[0], color[1], color[2]))
    rPr.append(color_el)
    if bold:
        rPr.append(OxmlElement('w:b'))
    r.append(rPr)
    t = OxmlElement('w:t')
    t.text = "1"
    r.append(t)
    fld.append(r)
    paragraph._p.append(fld)


def add_right_tab(paragraph, position_in):
    pPr = paragraph._p.get_or_add_pPr()
    tabs = OxmlElement('w:tabs')
    tab = OxmlElement('w:tab')
    tab.set(qn('w:val'), 'right')
    tab.set(qn('w:pos'), str(int(position_in * 1440)))
    tabs.append(tab)
    pPr.append(tabs)


def add_bottom_border_to_paragraph(paragraph, color=BLUE_MID_HEX, sz=10, space=1):
    pPr = paragraph._p.get_or_add_pPr()
    pBdr = OxmlElement('w:pBdr')
    bottom = OxmlElement('w:bottom')
    bottom.set(qn('w:val'), 'single')
    bottom.set(qn('w:sz'), str(sz))
    bottom.set(qn('w:space'), str(space))
    bottom.set(qn('w:color'), color)
    pBdr.append(bottom)
    pPr.append(pBdr)


def set_no_table_autofit_layout(table):
    tblPr = table._tbl.tblPr
    layout = OxmlElement('w:tblLayout')
    layout.set(qn('w:type'), 'fixed')
    tblPr.append(layout)


def make_table(container, rows, cols, width_in=7.32):
    t = container.add_table(rows=rows, cols=cols)
    t.alignment = WD_TABLE_ALIGNMENT.LEFT
    set_no_table_autofit_layout(t)
    t.autofit = False
    return t


def set_table_indent(table, pts):
    """Set the table's left indent (w:tblInd) in points -- positive values
    shift the table right, negative values shift it left of the normal text
    margin. Used to compensate for Word's paragraph-border overshoot (see
    RULE_OVERSHOOT_PT) so a table's edges can be made to line up exactly
    with a rule rendered above it."""
    tblPr = table._tbl.tblPr
    ind = OxmlElement('w:tblInd')
    ind.set(qn('w:w'), str(int(pts * 20)))
    ind.set(qn('w:type'), 'dxa')
    tblPr.append(ind)


# ---------------------------------------------------------------------------
# GOLD-BAR CALLOUT BOX
# ---------------------------------------------------------------------------

def add_gold_bar_box(doc, label, body_text, tint=TINT_BLUE, content_width=7.32):
    t = make_table(doc, 1, 2, content_width)
    set_col_widths(t, [0.078, content_width - 0.078])
    clear_table_borders(t)
    c0, c1 = t.rows[0].cells
    shade_cell(c0, GOLD_HEX)
    set_cell_margins(c0, 0, 0, 0, 0)
    shade_cell(c1, tint)
    set_cell_margins(c1, 5, 5, 5, 5)
    p = c1.paragraphs[0]
    p.paragraph_format.space_after = Pt(0)
    add_run(p, label + " | ", size=8, color=BLUE_MID, bold=True)
    add_run(p, body_text, size=8, color=INK, bold=False)
    set_table_keep_together(t)
    return t


def add_gold_bar_box_multiline(doc, caption, lines, tint=TINT_PALE, content_width=7.32):
    t = make_table(doc, 1, 2, content_width)
    set_col_widths(t, [0.078, content_width - 0.078])
    clear_table_borders(t)
    c0, c1 = t.rows[0].cells
    shade_cell(c0, GOLD_HEX)
    set_cell_margins(c0, 0, 0, 0, 0)
    shade_cell(c1, tint)
    set_cell_margins(c1, 5, 5, 5, 5)
    p0 = c1.paragraphs[0]
    p0.paragraph_format.space_after = Pt(4)
    add_run(p0, caption, size=9, color=NAVY_TEXT, bold=True)
    for label, body in lines:
        p = c1.add_paragraph()
        p.paragraph_format.space_after = Pt(3)
        add_run(p, label + " ", size=8, color=BLUE_MID, bold=True)
        add_run(p, body, size=8, color=INK, bold=False)
    set_table_keep_together(t)
    return t


# ---------------------------------------------------------------------------
# SECTION HEADING BLOCK
# ---------------------------------------------------------------------------

def add_section_heading(doc, roman, section_no, title, guiding_question, content_width=7.32):
    t = make_table(doc, 1, 2, content_width)
    set_col_widths(t, [0.625, content_width - 0.625])
    clear_table_borders(t)
    row = t.rows[0]
    set_row_height_exact(row, 58)
    c0, c1 = row.cells
    shade_cell(c0, GOLD_HEX)
    set_cell_vertical_alignment(c0, 'center')
    set_cell_margins(c0, 0, 0, 0, 0)
    p0 = c0.paragraphs[0]
    p0.alignment = WD_ALIGN_PARAGRAPH.CENTER
    add_run(p0, roman, size=18, color=NAVY_TEXT, bold=True)

    shade_cell(c1, NAVY_FILL_HEX)
    set_cell_vertical_alignment(c1, 'top')
    set_cell_margins(c1, 8, 4, 9, 4)
    p1 = c1.paragraphs[0]
    p1.paragraph_format.space_after = Pt(1)
    p1.paragraph_format.line_spacing = 1.0
    add_run(p1, f"SECTION {section_no} | ", size=8.5, color=BLUE_LIGHT, bold=True)
    p2 = c1.add_paragraph()
    p2.paragraph_format.space_after = Pt(1)
    p2.paragraph_format.line_spacing = 1.0
    add_run(p2, title, size=17, color=WHITE, bold=True)
    p3 = c1.add_paragraph()
    p3.paragraph_format.space_after = Pt(0)
    p3.paragraph_format.line_spacing = 1.0
    add_run(p3, guiding_question, size=8.5, color=WHITE, bold=False)
    set_table_keep_together(t)
    return t


# ---------------------------------------------------------------------------
# DEFAULT TABLE
# ---------------------------------------------------------------------------

def add_default_table(doc, headers, rows, col_widths_in, bold_cols=1, content_width=7.32):
    ncols = len(headers)
    t = make_table(doc, 1 + len(rows), ncols, content_width)
    set_col_widths(t, col_widths_in)
    hdr = t.rows[0]
    for j, htext in enumerate(headers):
        cell = hdr.cells[j]
        shade_cell(cell, NAVY_FILL_HEX)
        set_cell_margins(cell, 4, 4, 4, 4)
        p = cell.paragraphs[0]
        p.paragraph_format.space_after = Pt(0)
        add_run(p, htext, size=8, color=WHITE, bold=True)
    for i, rowdata in enumerate(rows):
        tint = TINT_BLUE if i % 2 == 0 else TINT_PALE
        trow = t.rows[i + 1]
        for j, cellval in enumerate(rowdata):
            cell = trow.cells[j]
            shade_cell(cell, tint)
            set_cell_margins(cell, 4, 4, 4, 4)
            p = cell.paragraphs[0]
            p.paragraph_format.space_after = Pt(0)
            is_bold = j < bold_cols
            add_run(p, cellval, size=8, color=NAVY_TEXT, bold=is_bold)
    set_table_horizontal_borders(t)
    set_table_keep_together(t)
    return t


# ---------------------------------------------------------------------------
# LABEL-COLUMN TABLE
# ---------------------------------------------------------------------------

def add_label_column_table(doc, rows, content_width=7.32, label_width=1.61):
    t = make_table(doc, len(rows), 2, content_width)
    set_col_widths(t, [label_width, content_width - label_width])
    for i, (label, value) in enumerate(rows):
        c0, c1 = t.rows[i].cells
        shade_cell(c0, NAVY_FILL_HEX)
        set_cell_margins(c0, 4, 4, 4, 4)
        p0 = c0.paragraphs[0]
        p0.paragraph_format.space_after = Pt(0)
        add_run(p0, label, size=8.5, color=WHITE, bold=True)
        shade_cell(c1, "FFFFFF")
        set_cell_margins(c1, 4, 4, 4, 4)
        p1 = c1.paragraphs[0]
        p1.paragraph_format.space_after = Pt(0)
        add_run(p1, value, size=8.5, color=NAVY_TEXT, bold=False)
    set_table_horizontal_borders(t)
    set_table_keep_together(t)
    return t


# ---------------------------------------------------------------------------
# PAIRED-COLUMN TABLE -- with numbered-list support
# ---------------------------------------------------------------------------

def _fill_body_cell(cell, content):
    """content is either a plain string (single paragraph) or a list of
    strings, rendered as numbered bullets (1. 2. 3. ...) each its own
    paragraph within the cell -- the sanctioned exception to the report's
    general no-bullet-point-padding rule, used only where content is
    genuinely enumerable."""
    if isinstance(content, (list, tuple)):
        first = True
        for i, item in enumerate(content, start=1):
            p = cell.paragraphs[0] if first else cell.add_paragraph()
            first = False
            p.paragraph_format.space_after = Pt(4) if i < len(content) else Pt(0)
            add_run(p, f"{i}. ", size=8, color=INK, bold=True)
            add_run(p, item, size=8, color=INK, bold=False)
    else:
        p = cell.paragraphs[0]
        p.paragraph_format.space_after = Pt(0)
        add_run(p, content, size=8, color=INK, bold=False)


def add_paired_column_table(doc, label1, label2, body1, body2, content_width=7.32):
    t = make_table(doc, 2, 2, content_width)
    set_col_widths(t, [content_width / 2, content_width / 2])
    c0, c1 = t.rows[0].cells
    for c, txt in ((c0, label1), (c1, label2)):
        shade_cell(c, TINT_BLUE)
        set_cell_margins(c, 4, 4, 4, 4)
        p = c.paragraphs[0]
        p.paragraph_format.space_after = Pt(0)
        add_run(p, txt, size=8, color=BLUE_MID, bold=True)
    c0, c1 = t.rows[1].cells
    for c, content in ((c0, body1), (c1, body2)):
        shade_cell(c, TINT_PALE)
        set_cell_margins(c, 4, 4, 4, 4)
        _fill_body_cell(c, content)
    set_table_horizontal_borders(t)
    set_table_keep_together(t)
    return t


# ---------------------------------------------------------------------------
# FINDING ROW
# ---------------------------------------------------------------------------

def add_finding(doc, number, headline, evidence, why, alt, implication, content_width=7.32):
    t = make_table(doc, 1, 2, content_width)
    sidebar_w = 31 / 72
    set_col_widths(t, [sidebar_w, content_width - sidebar_w])
    clear_table_borders(t)
    c0, c1 = t.rows[0].cells
    shade_cell(c0, BLUE_MID_HEX)
    shade_cell(c1, TINT_BLUE)
    set_cell_vertical_alignment(c0, 'center')
    set_cell_margins(c0, 0, 0, 0, 0)
    set_cell_margins(c1, 5, 5, 5, 5)
    p0 = c0.paragraphs[0]
    p0.alignment = WD_ALIGN_PARAGRAPH.CENTER
    add_run(p0, str(number), size=16, color=WHITE, bold=True)
    p1 = c1.paragraphs[0]
    p1.paragraph_format.space_after = Pt(5)
    add_run(p1, headline, size=13, color=NAVY_TEXT, bold=True)
    p2 = c1.add_paragraph()
    p2.paragraph_format.space_after = Pt(5)
    add_run(p2, "EVIDENCE AND INTERPRETATION. ", size=8, color=BLUE_MID, bold=True)
    add_run(p2, evidence, size=8, color=INK, bold=False)
    p3 = c1.add_paragraph()
    p3.paragraph_format.space_after = Pt(5)
    add_run(p3, "WHY IT MATTERS. ", size=8, color=BLUE_MID, bold=True)
    add_run(p3, why, size=8, color=INK, bold=False)
    p4 = c1.add_paragraph()
    p4.paragraph_format.space_after = Pt(5)
    add_run(p4, "CREDIBLE ALTERNATIVE. ", size=8, color=BLUE_MID, bold=True)
    add_run(p4, alt, size=8, color=INK, bold=False)
    p5 = c1.add_paragraph()
    p5.paragraph_format.space_after = Pt(0)
    add_run(p5, "Executive implication. ", size=8, color=INK, bold=True)
    add_run(p5, implication, size=8, color=INK, bold=False)
    set_table_keep_together(t)
    return t


# ---------------------------------------------------------------------------
# DOCUMENT SETUP
# ---------------------------------------------------------------------------

doc = Document()

style = doc.styles['Normal']
style.font.name = FONT
style.font.size = Pt(8)
rpr = style.element.get_or_add_rPr()
rFonts = rpr.find(qn('w:rFonts'))
if rFonts is None:
    rFonts = OxmlElement('w:rFonts')
    rpr.append(rFonts)
rFonts.set(qn('w:ascii'), FONT)
rFonts.set(qn('w:hAnsi'), FONT)

CONTENT_WIDTH = 7.32

sec0 = doc.sections[0]
sec0.page_width = Inches(8.5)
sec0.page_height = Inches(11)
sec0.left_margin = Inches(40/72)
sec0.right_margin = Inches(40/72)
sec0.top_margin = Inches(30/72)
sec0.bottom_margin = Inches(20/72)
sec0.header_distance = Inches(0.15)
sec0.footer_distance = Inches(0.2)

# True printable text width (page width minus left/right margins) vs. the
# narrower CONTENT_WIDTH every box/table in this document is built at. Used
# by new_paragraph() to pull free-standing body-paragraph text in to the
# same right edge as the boxes, instead of wrapping at the wider true margin.
_TRUE_TEXT_WIDTH_PT = (sec0.page_width.inches - sec0.left_margin.inches - sec0.right_margin.inches) * 72
BODY_RIGHT_INDENT_PT = _TRUE_TEXT_WIDTH_PT - (CONTENT_WIDTH * 72)

ANALYST_NAME = "Michael W. Herman"
TITLE = "Chief Digital Officer"
FIRM_NAME = "Web 7.0 Foundation"
ANALYST_EMAIL = "mwherman@parallelspace.net"
ANALYST_LINKEDIN = "https://www.linkedin.com/in/mwherman/"
PUB_DATE = "December 4, 2026"
TARGET = "Deloitte CE"
TARGET_UPPER = "DELOITTE CE, PRAGUE"

# ---------------------------------------------------------------------------
# COVER PAGE
# ---------------------------------------------------------------------------

masthead = make_table(doc, 1, 2, CONTENT_WIDTH)
set_col_widths(masthead, [1.7, CONTENT_WIDTH - 1.7])
clear_table_borders(masthead)
mrow = masthead.rows[0]
set_row_height_exact(mrow, 126)
mc0, mc1 = mrow.cells
shade_cell(mc0, NAVY_FILL_HEX)
shade_cell(mc1, NAVY_FILL_HEX)
set_cell_vertical_alignment(mc0, 'center')
set_cell_vertical_alignment(mc1, 'center')
set_cell_margins(mc0, 0, 0, 0, 0)
set_cell_margins(mc1, 4, 4, 4, 12)

AVATAR_IMG = "mwherman-linkedin.jpeg"
p_avatar = mc0.paragraphs[0]
p_avatar.alignment = WD_ALIGN_PARAGRAPH.CENTER
if os.path.exists(AVATAR_IMG):
    p_avatar.add_run().add_picture(AVATAR_IMG, width=Inches(92/72), height=Inches(92/72))
else:
    avatar_table = mc0.add_table(rows=1, cols=1)
    avatar_table.alignment = WD_TABLE_ALIGNMENT.CENTER
    acell = avatar_table.rows[0].cells[0]
    acell.width = Inches(0.9)
    avatar_table.rows[0].height = Inches(0.9)
    shade_cell(acell, "E8F1F7")
    set_cell_vertical_alignment(acell, 'center')
    ap = acell.paragraphs[0]
    ap.alignment = WD_ALIGN_PARAGRAPH.CENTER
    add_run(ap, "MWH", size=16, color=NAVY_TEXT, bold=True)

p_word = mc1.paragraphs[0]
p_word.alignment = WD_ALIGN_PARAGRAPH.RIGHT
p_word.paragraph_format.space_after = Pt(2)
add_run(p_word, "Web ", size=11, color=WHITE, bold=True)
add_run(p_word, "7.0", size=11, color=GOLD, bold=True)
add_run(p_word, " Foundation", size=11, color=WHITE, bold=True)

p_title = mc1.add_paragraph()
p_title.alignment = WD_ALIGN_PARAGRAPH.RIGHT
p_title.paragraph_format.space_after = Pt(4)
add_run(p_title, TITLE, size=11, color=WHITE, bold=True)

p_rule = mc1.add_paragraph()
p_rule.alignment = WD_ALIGN_PARAGRAPH.RIGHT
p_rule.paragraph_format.space_after = Pt(4)
add_bottom_border_to_paragraph(p_rule, color=GOLD_HEX, sz=12, space=1)
add_run(p_rule, "        ", size=4, color=WHITE)

p_tags = mc1.add_paragraph()
p_tags.alignment = WD_ALIGN_PARAGRAPH.RIGHT
p_tags.paragraph_format.space_after = Pt(0)
add_run(p_tags, "Professional Services GTM  \u2022  Big Four Positioning  \u2022  AI Discoverability  \u2022  Brand & Proof Gap",
        size=9, color=GOLD, bold=True)

set_table_keep_together(masthead)

doc.add_paragraph().paragraph_format.space_after = Pt(6)

p_kick = new_paragraph(doc, space_before=8, space_after=4)
add_run(p_kick, f"{TARGET_UPPER}, CZECHIA  |  {PUB_DATE.upper()}", size=9, color=BLUE_MID, bold=True)

p_h1 = new_paragraph(doc, space_before=0, space_after=2)
add_run(p_h1, "Deloitte CE, Prague, Czechia", size=23.5, color=NAVY_TEXT, bold=True)

p_h2 = new_paragraph(doc, space_before=0, space_after=8)
add_run(p_h2, "Comprehensive Outside-In GTM Perspective", size=21.5, color=NAVY_TEXT, bold=True)

p_desc = new_paragraph(doc, space_before=0, space_after=14)
add_run(p_desc, "A public-evidence hypothesis of ideal customer fit and go-to-market effectiveness "
                "for Deloitte Central Europe's Prague-anchored Czech/Slovak practice, prepared for "
                "executive review.", size=10.5, color=GREY, bold=False)

meta_rows = [
    ("PREPARED FOR", "Deloitte CE leadership and go-to-market stakeholders"),
    ("PREPARED BY", f"{ANALYST_NAME}, {TITLE}, {FIRM_NAME}"),
    ("PUBLICATION DATE", PUB_DATE),
    ("EVIDENCE BASIS", "Public sources only \u2014 no internal, non-public, or confidential information "
                       "was used or implied"),
]
meta_t = make_table(doc, 4, 2, CONTENT_WIDTH)
set_col_widths(meta_t, [CONTENT_WIDTH * 0.28, CONTENT_WIDTH * 0.72])
for i, (label, value) in enumerate(meta_rows):
    c0, c1 = meta_t.rows[i].cells
    tint = TINT_BLUE if i % 2 == 0 else TINT_PALE
    shade_cell(c0, tint)
    shade_cell(c1, tint)
    set_cell_margins(c0, 4, 4, 4, 4)
    set_cell_margins(c1, 4, 4, 4, 4)
    p0 = c0.paragraphs[0]; p0.paragraph_format.space_after = Pt(0)
    add_run(p0, label, size=8, color=NAVY_TEXT, bold=True)
    p1 = c1.paragraphs[0]; p1.paragraph_format.space_after = Pt(0)
    add_run(p1, value, size=8, color=NAVY_TEXT, bold=False)
set_table_horizontal_borders(meta_t)
set_table_keep_together(meta_t)

doc.add_paragraph().paragraph_format.space_after = Pt(4)

p_cc_label = new_paragraph(doc, space_before=10, space_after=3)
add_run(p_cc_label, "COMPANY CONTEXT", size=9, color=BLUE_MID, bold=True)
p_cc = new_paragraph(doc, space_before=0, space_after=8, line_spacing=1.15)
add_run(p_cc,
    "Deloitte CE (Deloitte Central Europe) is a regional organization of entities operating "
    "under Deloitte Central Europe Holdings Limited, a Cyprus-registered holding company "
    "(incorporated 1997) affiliated with Deloitte Touche Tohmatsu Limited (DTTL), delivering "
    "audit, tax, legal, consulting, and financial advisory services across 19 Central and "
    "Eastern European territories through more than 12,000 people, per the firm's own current "
    "regional disclosure. Its Czech/Slovak-facing practice (deloitte.com/cz-sk) is headquartered "
    "at Churchill I, Italsk\u00e1 2581/67, Prague 2, and is itself split across at least four "
    "separately registered Czech legal entities (Advisory, Audit, BPS, and Cz Services), a "
    "structure typical of Big Four independence-rule compliance but one that makes a single, "
    "precise \u201csize of Deloitte in Czechia\u201d figure difficult to state from public "
    "sources alone. As of this writing, Deloitte CE is also one of 16 \u201cparticipating "
    "firms\u201d being brought into a new, more tightly coordinated Deloitte EMEA entity, "
    "effective 1 June 2026 \u2014 a structural change to the regional governance this report "
    "describes.", size=8, color=INK)

p_p_label = new_paragraph(doc, space_before=6, space_after=3)
add_run(p_p_label, "PURPOSE", size=9, color=BLUE_MID, bold=True)
p_p = new_paragraph(doc, space_before=0, space_after=8, line_spacing=1.15)
add_run(p_p, "This report develops an external analyst's hypothesis of who Deloitte CE's Prague-"
             "anchored go-to-market actually appears built for \u2014 as distinct from the global "
             "brand's own self-description \u2014 using only what a prospective buyer, partner, or "
             "investor could find by searching, and identifies the commercial questions most worth "
             "validating internally before further go-to-market investment.", size=8, color=INK)

p_h_label = new_paragraph(doc, space_before=6, space_after=3)
add_run(p_h_label, "HOW TO READ THIS REPORT", size=9, color=BLUE_MID, bold=True)
p_h = new_paragraph(doc, space_before=0, space_after=6, line_spacing=1.15)
add_run(p_h, "Each edition in this series follows the same seven-section structure, moving from "
             "top-level synthesis to progressively more granular, source-traceable analysis.",
        size=8, color=INK)

howto_rows = [
    ("EXECUTIVE SUMMARY", "The report's top-level judgment in two paragraphs"),
    ("I. ICP SUMMARY", "The apparent ideal customer profile and its evidentiary boundary"),
    ("II. PRINCIPAL VISIBLE GTM FINDINGS", "Five numbered findings, each with evidence, implication, and a genuine counter-reading"),
    ("III. UNDERLYING THEMES", "Cross-cutting patterns, including AI/answer-engine discoverability"),
    ("IV. DETAILED ICP ANALYSIS", "Five structured tables: targetable ICP, structural ICP, priority signals, buying system, negative fit"),
    ("V. AREAS FOR FOCUSED INQUIRY", "Five commercial questions most worth internal validation"),
    ("VI. RESEARCH SCOPE AND SOURCES", "Evidence categories, scope/limitations, and a full source table"),
]
add_default_table(doc, ["SECTION", "WHAT IT CONTAINS"], howto_rows, [2.3, CONTENT_WIDTH - 2.3])

# ---------------------------------------------------------------------------
# RUNNING HEADER / FOOTER
# ---------------------------------------------------------------------------

sec0.different_first_page_header_footer = True

header = sec0.header
header.is_linked_to_previous = False
hp = header.paragraphs[0]
hp.paragraph_format.space_after = Pt(0)
# NOTE ON ALIGNMENT: Word renders a paragraph bottom-border (this rule) a
# small, fixed amount beyond the paragraph's own indented text-box edges on
# each side -- confirmed by direct measurement of the rendered PDF with and
# without a right-indent applied: with no indent the rule draws from
# x=38.52pt to x=573.46pt (left_margin-1.48, right_margin+1.46); every
# CONTENT_WIDTH-based table/box in the body draws from x=39.96pt to
# x=567.09pt. To make the rendered rule land exactly on those box edges, the
# header paragraph needs an asymmetric indent that accounts for the overshoot
# on each side separately, not just a width/right-indent match to
# CONTENT_WIDTH (which is what the first attempt at this fix did, and why it
# under-corrected).
RULE_OVERSHOOT_LEFT_PT = 1.48
RULE_OVERSHOOT_RIGHT_PT = 1.46
_TRUE_LEFT_MARGIN_PT = sec0.left_margin.inches * 72
_TRUE_RIGHT_MARGIN_PT = sec0.right_margin.inches * 72
_BOX_LEFT_PT = 39.96   # measured left edge of CONTENT_WIDTH boxes
_BOX_RIGHT_PT = 567.09  # measured right edge of CONTENT_WIDTH boxes
hp.paragraph_format.left_indent = Pt(
    (_BOX_LEFT_PT + RULE_OVERSHOOT_LEFT_PT) - _TRUE_LEFT_MARGIN_PT)
hp.paragraph_format.right_indent = Pt(
    (sec0.page_width.inches * 72 - _TRUE_RIGHT_MARGIN_PT)
    - (_BOX_RIGHT_PT - RULE_OVERSHOOT_RIGHT_PT))
add_run(hp, f"{ANALYST_NAME} | PANDO REPORT SERIES | ", size=8, color=NAVY_TEXT, bold=True)
add_run(hp, TARGET_UPPER, size=8, color=BLUE_MID, bold=True)
add_bottom_border_to_paragraph(hp, color=BLUE_MID_HEX, sz=10, space=8)

fp_header = sec0.first_page_header
fp_header.is_linked_to_previous = False

footer = sec0.footer
footer.is_linked_to_previous = False
fp = footer.paragraphs[0]
fp.alignment = WD_ALIGN_PARAGRAPH.CENTER
fp.paragraph_format.space_after = Pt(0)
add_run(fp, f"{ANALYST_NAME} | {TITLE} | Comprehensive Outside-In GTM Perspective | Page ", size=8, color=GREY, bold=False)
add_page_field(fp, size=8.5, color=INK, bold=False)

fp_footer = sec0.first_page_footer
fp_footer.is_linked_to_previous = False

# ---------------------------------------------------------------------------
# EXECUTIVE SUMMARY
# ---------------------------------------------------------------------------

p_es = new_paragraph(doc, space_before=0, space_after=8)
add_run(p_es, "EXECUTIVE SUMMARY", size=16, color=NAVY_TEXT, bold=True)

p_es1 = new_paragraph(doc, space_before=0, space_after=8, line_spacing=1.15)
add_run(p_es1,
    "Deloitte CE's Czech/Slovak-facing public presence is, in almost every visible respect, a "
    "local instance of a globally standardized Big Four GTM system: the same navigation "
    "taxonomy, typography, navy/gold color system, and DTTL legal boilerplate as the Central "
    "Europe regional site and, by the firm's own description of a global network, almost "
    "certainly every other country site. Genuinely local differentiation is concentrated in a "
    "small number of recurring, named programmes: a quarterly Deloitte M&A Index tracking Czech "
    "transaction volume, the Czechia Best Managed Companies recognition (35 awardees in its "
    "sixth 2025 cycle), the \u010cesk\u00e1 elita ranking of the 100 most valuable Czech-owned "
    "companies produced jointly with Seznam Zpr\u00e1vy, and the Deloitte Central Europe "
    "Technology Fast 50, now in its 26th edition. Named-client proof of Czech delivery quality "
    "is otherwise thin: the one detailed, Czech-authored case study located (a Google Looker "
    "business-intelligence implementation) does not name its own client anywhere in its text. "
    "The firm's regional scale, by contrast, is real and well-evidenced \u2014 Deloitte Central "
    "Europe currently describes itself as serving clients through more than 12,000 people across "
    "19 territories, and its Czech operation specifically is estimated at roughly 1,353 "
    "employees by an independent Czech employer-review platform.", size=8, color=INK)

p_es2 = new_paragraph(doc, space_before=0, space_after=4, line_spacing=1.15)
add_run(p_es2,
    "Two developments sharpen the commercial picture this edition captures. First, Deloitte "
    "announced in February 2026 that it will fold Deloitte Central Europe, alongside 15 other "
    "regional member firms, into a newly unified Deloitte EMEA entity effective 1 June 2026 \u2014 "
    "a governance consolidation (\u20ac20 billion combined revenue, 132,000 professionals, \u20ac1.5 "
    "billion earmarked for AI investment) that plausibly reshapes how CE-level decisions, "
    "including go-to-market investment, get made, even though each underlying country practice "
    "is reported to remain legally and operationally responsible for its own market. Second, a "
    "live, multi-query test of an AI answer engine \u2014 run across category, problem, and "
    "comparison questions that do not name Deloitte \u2014 consistently surfaced Big Four peers "
    "(PwC, EY, KPMG), mid-tier firms (Grant Thornton, TPA Group, V4 Group, KR Group), and the "
    "model's own hedge that \u201cthere isn't one single firm universally recognized as the "
    "best,\u201d without Deloitte being named as a leading answer in any of the three tests. For an "
    "incumbent whose Czech business plausibly runs on RFP processes, auditor-rotation mandates, "
    "and inherited global relationships, this AI-discoverability gap may not matter to its "
    "current book of business \u2014 but it is a real, measurable, and closable blind spot if "
    "Deloitte CE wants to win net-new, non-incumbent mandates in a research layer where buyers "
    "increasingly start their search with a question, not a brand name.", size=8, color=INK)

doc.add_page_break()

# ---------------------------------------------------------------------------
# SECTION I - ICP SUMMARY
# ---------------------------------------------------------------------------

add_section_heading(doc, "I", "I", "ICP SUMMARY",
    "Who does the visible evidence say Deloitte CE's Prague-anchored practice is actually built to serve?")

doc.add_paragraph().paragraph_format.space_after = Pt(2)

add_gold_bar_box(doc, "APPARENT ICP",
    "The strongest public-evidence reading is a large, audit-mandated or deal-active Czech/Slovak "
    "corporate; a multinational's local subsidiary needing globally consistent tax, transfer-"
    "pricing, and compliance treatment; a public-sector body running a large transformation RFP; "
    "or a mid-to-large privately-owned Czech company seeking the credibility signal of the firm's "
    "Best Managed Companies recognition \u2014 buyers who select a professional-services partner "
    "through formal procurement, auditor rotation, or inherited relationship rather than through "
    "organic search, curated-directory discovery, or an AI answer engine. This is a reasonable "
    "interpretation from the site's content mix, the regional scale disclosed on Deloitte's own "
    "current CE site, and the firm's absence from three independently phrased AI-answer-engine "
    "test queries, not a confirmed fact; a credible alternative is that Deloitte CE wins "
    "meaningful net-new digital/AI or mid-market work through channels (global account teams, "
    "RFP shortlists, partner relationships) this outside-in analysis cannot observe.",
    tint=TINT_BLUE)

doc.add_paragraph().paragraph_format.space_after = Pt(4)

icp_lines = [
    ("BEST-FIT ACCOUNTS.", "Large or audit-mandated Czech/Slovak corporates, PE-backed companies in "
        "active M&A situations, multinational subsidiaries needing globally standardized tax/"
        "transfer-pricing/audit treatment, public-sector bodies, and privately-owned Czech mid-caps "
        "in or aspiring to the Best Managed Companies or \u010cesk\u00e1 elita cohorts."),
    ("BUYER ROLES.", "CFO, Head of Tax, General Counsel, audit committee / those responsible for "
        "statutory auditor appointment and EU-mandated rotation, Chief Procurement Officer or RFP "
        "evaluation committee, and founder/owner of a family business for Deloitte Private "
        "engagements \u2014 not, on this evidence, a head of digital/growth at a mid-market "
        "technology-native company sourcing a vendor from a curated online directory or an AI "
        "chat assistant."),
    ("BUYING SIGNALS.", "An approaching statutory audit tender or mandatory auditor rotation, an "
        "active M&A process (buy- or sell-side), a large ERP/cloud/SAP/Salesforce transformation "
        "programme, a new CEE market-entry decision, a CSRD/ESRS sustainability-reporting "
        "obligation, or participation in \u2014 or aspiration toward \u2014 the Best Managed "
        "Companies or \u010cesk\u00e1 elita recognitions."),
    ("WHO YOU SAY YOU TARGET VS WHO APPEARS TO FIT BEST.", "The homepage and service pages speak in "
        "global, undifferentiated enterprise terms across the same templated services and "
        "industries taxonomy used worldwide, spanning everything from Audit to Generative AI. The "
        "best-supported Czech fit is narrower: large audit-mandated entities, active deal "
        "situations, and the self-selected Best Managed Companies / \u010cesk\u00e1 elita cohort "
        "\u2014 not evidence of deep, well-documented penetration into earlier-stage, SMB, or "
        "digitally-sourced technology buyers."),
    ("WHO NOT TO TARGET.", "Pre-revenue or early-stage companies, micro-businesses, and any buyer "
        "price-sensitive enough to prefer firms explicitly positioned as leaner alternatives to Big "
        "Four overhead (Grant Thornton, Forvis Mazars, RSM, TPA Group) \u2014 the public record "
        "gives no indication Deloitte CE competes for this segment on price, on organic "
        "discoverability, or in AI-answer-engine results."),
]
add_gold_bar_box_multiline(doc, "EXECUTIVE ICP SUMMARY", icp_lines, tint=TINT_PALE)

doc.add_paragraph().paragraph_format.space_after = Pt(4)

add_gold_bar_box(doc, "MATERIAL BOUNDARY",
    "Public evidence can establish what Deloitte CE says about itself, its regional scale as "
    "disclosed on its own current CE and cz-sk sites, its Czech legal-entity structure as recorded "
    "in business registries and employer-review platforms, and how it is discussed in independent "
    "trade press, review platforms, curated directories, and a live AI answer-engine test. It "
    "cannot establish actual Czech client identities or engagement economics, win rates against "
    "PwC/EY/KPMG, a true consolidated Czech headcount or revenue figure across its roughly four "
    "local entities, or whether net-new digital/AI business is won through channels invisible to "
    "outside-in research. Two claims in this report rest on a single corroborating source each and "
    "are flagged accordingly: the 1,353-employee Czech headcount estimate (Atmoskop.cz only) and "
    "the characterization of post-EMEA-launch governance (Deloitte's own press materials only, "
    "since the change has not yet taken effect at the time of writing).", tint=TINT_BLUE)

p_trans1 = new_paragraph(doc, space_before=6, space_after=0)
add_run(p_trans1, "Detailed ICP analysis, the supporting findings, and the open questions this "
                  "creates follow in the sections below.", size=8, color=GREY)

doc.add_page_break()

# ---------------------------------------------------------------------------
# SECTION II - PRINCIPAL VISIBLE GTM FINDINGS
# ---------------------------------------------------------------------------

add_section_heading(doc, "II", "II", "PRINCIPAL VISIBLE GTM FINDINGS",
    "What does Deloitte CE's visible go-to-market actually show, and what can be inferred from it?")

doc.add_paragraph().paragraph_format.space_after = Pt(2)

add_finding(doc, 1,
    "The cz-sk public site is a near-total template of the global Deloitte CMS, with Czech-specific "
    "differentiation limited to a handful of locally-authored content hubs.",
    "The cz-sk site's navigation (Who we are / What we do / Our Thinking / Careers), typography, "
    "navy/gold color system, \u201cGLOBAL - EN\u201d site-selector widget, and legal disclaimer "
    "about DTTL and its member firms are structurally identical to Deloitte's Central Europe "
    "regional site and, by the firm's own description of a worldwide network, almost certainly to "
    "every other country site, including Deloitte's own EMEA press-room pages. Locally "
    "differentiated content amounts to a quarterly Deloitte M&A Index, the Czechia Best Managed "
    "Companies recognition programme (35 awardees in 2025), the \u010cesk\u00e1 elita ranking "
    "produced with Seznam Zpr\u00e1vy, a Czech press room and country desks, and a small number of "
    "Czech-authored blog posts and case studies.",
    "For an enterprise buyer running a formal RFP, this is largely immaterial \u2014 brand and "
    "global backing carry more weight than local web polish. For a mid-market or newer buyer "
    "researching \u201cwho's good at X in Czechia specifically,\u201d however, there is relatively "
    "little Czech-specific proof available to differentiate Deloitte from PwC, EY, or KPMG's "
    "equally templated country sites.",
    "Big Four firms deliberately standardize global web presence for brand consistency and DTTL "
    "network governance \u2014 this is a structural feature of operating as a confederation of "
    "member firms, not a GTM failure specific to Deloitte. A disprove-oriented check of PwC's "
    "(\u201cwe are part of a worldwide network... in 157 countries\u201d) and EY's Czech \u201cabout "
    "us\u201d pages shows the same templated pattern, so this is an industry norm rather than a "
    "distinguishing weakness; notably, EY's Czech page does break from the template in one respect "
    "(see Finding 2's credible alternative) by publishing a specific local headcount and client "
    "count, which Deloitte's cz-sk site does not appear to do in the pages reviewed.",
    "Website-based competitive differentiation among the Czech Big Four is weak by design; actual "
    "competitive differentiation most plausibly plays out in relationship, RFP, and referral "
    "channels that this outside-in analysis cannot observe.")

doc.add_paragraph().paragraph_format.space_after = Pt(2)

add_finding(doc, 2,
    "Czech-specific named-client proof is extremely thin \u2014 the one detailed case study found "
    "anonymizes its own client, while a direct competitor publishes specific local client and "
    "headcount figures.",
    "The cz-sk case-studies collection and consulting case-studies pages route mostly to generic, "
    "globally-shared templates. The single Czech-authored, detailed case study located (\u201cCase "
    "Study with Google Looker implementation,\u201d a cloud/BI engagement published under the "
    "Artificial Intelligence & Data service line) does not name its client anywhere in the page "
    "text reviewed. By contrast, EY's own \u201cEY in the Czech Republic\u201d page states the firm "
    "has \u201cover 1,100 employees working in offices in Prague, Brno and Ostrava,\u201d serves "
    "\u201calmost two thousand Czech and international clients,\u201d and names working for "
    "\u201ctwenty companies from the Czech top 30 and... the six largest banks in the country.\u201d",
    "A prospective Czech enterprise buyer trying to evaluate Deloitte's local delivery track record "
    "\u2014 as distinct from the global brand's reputation \u2014 would find almost no public, "
    "Czech-specific, named-client evidence to examine, while a same-tier competitor's local page "
    "offers concrete (if still unnamed-client) scale and penetration metrics that are easier to "
    "benchmark against.",
    "Client confidentiality is standard and often contractually or professionally required in audit "
    "and consulting work; the firm's real proof points for audit clients specifically appear by law "
    "in those clients' own annual reports and audit opinions, not on Deloitte's marketing pages. A "
    "disprove-oriented search for an un-anonymized, Czech-named Deloitte case study elsewhere on "
    "the cz-sk domain did not surface one, which is consistent with, but does not conclusively "
    "prove, a deliberate confidentiality-driven pattern rather than simple content under-investment.",
    "Deloitte CE's Czech GTM is not optimized to win trust via published proof; it appears to rely "
    "on RFP processes, personal relationships, and inherited global brand equity to carry that "
    "weight instead, in a market where at least one direct competitor is willing to publish more.")

doc.add_paragraph().paragraph_format.space_after = Pt(2)

add_finding(doc, 3,
    "The Czech/Slovak Deloitte organization is legally fragmented across at least four distinct "
    "registered entities, and no single public source reconciles a total Czech headcount or "
    "revenue figure.",
    "Deloitte's own cz-sk legal-information page names Deloitte Advisory s.r.o. (IC\u0326O "
    "27582167) as the entity of record at the Prague 2 Churchill I address; Czech business-"
    "registry and data-aggregator profiles separately identify Deloitte Audit s.r.o. (IC\u0326O "
    "49620592), Deloitte BPS a.s. (IC\u0326O 27160831, part of the \u201cDeloitte Central Europe "
    "Holdings Limited\u201d group per Czech business-data aggregator ceskadata.cz), and Deloitte "
    "Cz Services s.r.o. (100\u2013199 employees per EMIS, 2024). Independent sources give "
    "materially different headcount estimates depending on entity and country scope: Atmoskop.cz "
    "estimates roughly 1,353 employees for \u201cDeloitte\u201d at the Prague 2 address; EMIS lists "
    "100\u2013199 at the Cz Services entity alone; the Central Europe parent discloses over 12,000 "
    "people across all 19 territories combined.",
    "A buyer or analyst sizing \u201chow big is Deloitte in Czechia\u201d from public sources alone "
    "will get inconsistent answers depending on which entity or aggregation method is used \u2014 a "
    "meaningful diligence trap for anyone citing a single figure without checking its entity scope.",
    "Entity separation \u2014 especially Audit versus Advisory/Consulting \u2014 is often legally "
    "mandated under EU audit regulation to preserve auditor independence, so this fragmentation is "
    "most plausibly a compliance feature rather than an organizational weakness. A disprove-"
    "oriented search for a single authoritative consolidated Czech figure from Deloitte itself "
    "returned none in the pages reviewed, which is consistent with, but does not prove, the "
    "compliance-driven explanation.",
    "Any outside-in sizing of \u201cDeloitte Czechia\u201d should be treated as directional, not "
    "precise, and cross-checked against the better-anchored regional figure (12,000+ people, 19 "
    "territories, per Deloitte CE's own current disclosure).")

doc.add_paragraph().paragraph_format.space_after = Pt(2)

add_finding(doc, 4,
    "Local employer-brand signal is mixed, and at least one widely surfaced platform statistic "
    "appears internally implausible.",
    "Glassdoor rates \u201cDeloitte Czech Republic\u201d at 4.1 out of 5 across 179 company reviews, "
    "above its cited 3.7 Management & Consulting industry average, but a separately indexed "
    "Glassdoor page for \u201cDeloitte Reviews in Prague\u201d reports 112,738 reviews \u2014 a "
    "figure roughly two orders of magnitude larger than any credible Czech or even Central "
    "European Deloitte headcount estimate, suggesting that count aggregates a much broader, "
    "non-Prague-specific Glassdoor index rather than genuine local review volume. Atmoskop.cz, a "
    "Czech-specific employer-review platform fetched directly, shows the same employer with "
    "materially more moderate category scores from a much smaller, more locally-grounded sample: "
    "work-life balance 66%, manager trust 68%, salary satisfaction 64%, across 53 comments from "
    "roughly 86 respondents, against its own \u02dc1,353-employee estimate.",
    "The Czech-specific platform is plausibly a more locally-calibrated, less globally self-"
    "selected sample than the international Glassdoor pool; its more moderate scores on manager "
    "trust and compensation satisfaction are a more locally-grounded read on how junior and "
    "mid-level Czech staff experience the firm day to day. The implausible Prague review count is "
    "itself a useful, separate finding about the limits of taking review-platform statistics at "
    "face value without checking internal consistency.",
    "Both platforms carry real self-selection and small-sample risk \u2014 Atmoskop's roughly "
    "86-respondent base is tiny relative to the firm's estimated Czech headcount \u2014 and neither "
    "should be read as definitive; a disprove-oriented check for a third, independent Czech "
    "employer platform corroborating either reading was not found in this research pass.",
    "For recruiting-specific GTM, the Czech-specific platform's more moderate scores on manager "
    "trust and compensation satisfaction are the more actionable local signal, even though "
    "English-language candidates researching the firm are far more likely to encounter the "
    "stronger, and in one instance data-quality-suspect, Glassdoor numbers first.")

doc.add_paragraph().paragraph_format.space_after = Pt(2)

add_finding(doc, 5,
    "In a live AI-answer-engine test across three independently phrased, non-brand-naming queries, "
    "Deloitte was not surfaced as a named leading answer in any of them.",
    "Three queries were run against a live, web-search-enabled AI answer engine (Anthropic API, "
    "Claude Sonnet 5, tested December 4, 2026), each written as a buyer would ask it and none "
    "naming Deloitte or any other firm: (1) a coordinated audit/tax/compliance program across "
    "Czech, Slovak, Polish, and Hungarian subsidiaries; (2) CSRD sustainability reporting across "
    "Central European subsidiaries; (3) financial due diligence and valuation advisors for a "
    "Prague-based M&A deal. Across all three, the model's answers surfaced the Big Four as a "
    "category (\u201cone of the Big Four... Deloitte, PwC, EY, or KPMG\u201d) and, in the CSRD "
    "query specifically, did name Deloitte among several firms as having \u201carguably the most "
    "visible region-specific CSRD research and benchmarking presence\u201d \u2014 but in no query "
    "did Deloitte appear as the clear, singularly recommended answer, and in two of the three "
    "(the audit/tax query and the M&A due-diligence query) Deloitte was named only as one "
    "undifferentiated member of the four-firm category, with PwC mentioned first or more "
    "prominently in the model's own differentiation language in the audit/tax test.",
    "For a buyer using an AI assistant as a first research step \u2014 an increasingly common "
    "pattern this report cannot size but can observe directly \u2014 Deloitte's Big Four brand "
    "recognition secures it a place in the generic \u201cBig Four\u201d answer set but does not "
    "reliably secure it the kind of specific, differentiated mention that would make a buyer type "
    "its name into the engagement next.",
    "This is a three-query, single-provider, single-session test \u2014 it cannot establish ranking "
    "stability across repeated queries, share of voice against PwC/EY/KPMG at scale, or how a "
    "second independent answer engine would behave; it is reported here as what it is (a live API "
    "test of one model's web-search-enabled mode on one day), not as a definitive verdict on "
    "Deloitte's AI visibility generally. It is also plausible Deloitte's Czech and CE work is "
    "overwhelmingly won through existing global account relationships and formal RFP processes "
    "that do not depend on AI-engine visibility at all, in which case this finding describes a "
    "future-facing risk rather than a current commercial problem.",
    "If Deloitte CE wants to win net-new, non-incumbent mandates as buyers increasingly start "
    "research with an AI assistant rather than a search engine or a brand name, its thin, "
    "undifferentiated presence in this test is a real, closable gap worth testing more "
    "systematically rather than leaving to inherited brand equity.")

doc.add_paragraph().paragraph_format.space_after = Pt(4)

add_gold_bar_box(doc, "GOVERNING COMMERCIAL TENSION",
    "Deloitte CE's Prague-anchored practice functions less like a challenger pursuing organic or "
    "AI-native discoverability and more like an incumbent harvesting an inherited global brand, a "
    "templated web presence, and relationship/RFP-driven demand \u2014 a posture well suited to its "
    "best-evidenced buyer (large, risk-averse enterprise and public-sector clients who procure via "
    "tender and auditor rotation, not via search or chat) but one that creates a genuine, "
    "measurable blind spot in the emerging AI-answer-engine research layer, just as the firm's own "
    "regional governance is itself being absorbed into a larger EMEA structure whose effect on "
    "local go-to-market investment and decision rights is not yet publicly documented in detail.",
    tint=TINT_BLUE)

doc.add_page_break()

# ---------------------------------------------------------------------------
# SECTION III - UNDERLYING THEMES
# ---------------------------------------------------------------------------

add_section_heading(doc, "III", "III", "UNDERLYING THEMES",
    "What cross-cutting patterns explain the findings above?")

doc.add_paragraph().paragraph_format.space_after = Pt(2)

def add_theme(doc, headline, summary, label1, label2, body1, body2):
    p1 = new_paragraph(doc, space_before=6, space_after=4, keep_with_next=True)
    add_run(p1, headline, size=16, color=NAVY_TEXT, bold=True)
    p2 = new_paragraph(doc, space_before=0, space_after=6, line_spacing=1.15, keep_with_next=True)
    add_run(p2, summary, size=8, color=INK)
    add_paired_column_table(doc, label1, label2, body1, body2)
    doc.add_paragraph().paragraph_format.space_after = Pt(2)

add_theme(doc,
    "Global brand as GTM infrastructure, local content as a thin topcoat",
    "Deloitte CE's Czech web presence functions primarily as a local rendering of globally "
    "standardized Big Four brand infrastructure, with genuinely locally-authored material limited "
    "to a small set of recurring programmes.",
    "EVIDENCE AND INTERPRETATION", "COMMERCIAL IMPLICATION / MEANINGFUL UNKNOWN",
    [
        "Identical navigation taxonomy, color system, and DTTL legal disclaimer appear across the "
        "cz-sk site, the Central Europe regional site, and even Deloitte's EMEA press-room pages.",
        "Locally-authored content is concentrated in four recurring programmes \u2014 the Deloitte "
        "M&A Index, Czechia Best Managed Companies, \u010cesk\u00e1 elita, and the CE Technology "
        "Fast 50 \u2014 plus a small number of blog-style case studies and a press room (dReport).",
        "No Czech-specific brand positioning distinguishes the cz-sk site from PwC's or EY's "
        "equally templated Czech sites in the pages reviewed, though EY differs by publishing "
        "specific local scale and client metrics Deloitte's cz-sk site does not appear to.",
    ],
    "Whether this uniformity is a deliberate, network-wide governance choice (most likely) or a "
    "sign of under-investment in local differentiation cannot be settled from outside; either way, "
    "a buyer comparing Big Four Czech practices on web content alone will find little to "
    "distinguish them, and EY's willingness to publish more specific local metrics is a small but "
    "real competitive data point.")

add_theme(doc,
    "Legal entity fragmentation complicates outside-in sizing, but is itself most plausibly a sign "
    "of regulatory compliance rather than instability",
    "At least four separately registered Czech Deloitte entities produce inconsistent third-party "
    "headcount and revenue estimates, a pattern best explained by EU auditor-independence rules "
    "rather than organizational weakness.",
    "EVIDENCE AND INTERPRETATION", "COMMERCIAL IMPLICATION / MEANINGFUL UNKNOWN",
    [
        "Deloitte's own legal-information page names Deloitte Advisory s.r.o. as the registered "
        "entity at its Prague address; Deloitte Audit s.r.o., Deloitte BPS a.s., and Deloitte Cz "
        "Services s.r.o. are separately registered per business-registry and data-aggregator "
        "sources.",
        "Third-party headcount estimates for \u201cDeloitte\u201d in Czechia range from roughly "
        "100\u2013199 at a single entity (EMIS, Cz Services) to approximately 1,353 for the whole "
        "Prague-address organization (Atmoskop.cz).",
        "Deloitte BPS a.s. is identified by a Czech business-data aggregator as belonging to the "
        "\u201cDeloitte Central Europe Holdings Limited\u201d group, consistent with the Cyprus-"
        "registered regional holding structure Deloitte CE operates under.",
    ],
    "A buyer or competitor sizing \u201cDeloitte in Czechia\u201d from any single public source risks "
    "material error; the regional figure (12,000+ people, 19 territories) is the better-anchored "
    "number for strategic comparison, though it is CE-wide, not Czech-specific.")

p1 = new_paragraph(doc, space_before=6, space_after=4, keep_with_next=True)
add_run(p1, "Thought leadership and award programmes, not case studies, are the primary "
            "locally-authored brand channel",
        size=16, color=NAVY_TEXT, bold=True)
p2 = new_paragraph(doc, space_before=0, space_after=6, line_spacing=1.15, keep_with_next=True)
add_run(p2, "Deloitte CE's most substantive, recurring, Czech-specific public output is "
            "data-and-recognition journalism \u2014 the quarterly M&A Index, the annual Best "
            "Managed Companies programme, the \u010cesk\u00e1 elita ranking, and the regional "
            "Technology Fast 50 \u2014 rather than client case studies.",
        size=8, color=INK)
add_paired_column_table(doc, "EVIDENCE AND INTERPRETATION", "COMMERCIAL IMPLICATION / MEANINGFUL UNKNOWN",
    [
        "Czechia Best Managed Companies 2025 recognized 35 Czech private companies in its sixth "
        "annual cycle, generating third-party coverage (award-recipient press releases from "
        "companies such as TVD, Servisbal, and Marketup) that functions as earned media for "
        "Deloitte.",
        "\u010cesk\u00e1 elita 2025, produced jointly with the major Czech outlet Seznam Zpr\u00e1vy, "
        "ranked the 100 most valuable Czech-owned companies (combined value over CZK 4 trillion), "
        "putting Deloitte's valuation methodology in front of a mainstream business-news audience.",
        "The Deloitte Central Europe Technology Fast 50, in its 26th edition in 2025, ranks the "
        "region's 50 fastest-growing technology companies (e.g., Oddin.gg ranked #1 in Czechia) "
        "\u2014 engaging Deloitte with the technology-sector ecosystem as a convener and ranker, "
        "even though Deloitte itself does not appear as a listed vendor in independent, buyer-"
        "facing Prague AI-agency directories (DesignRush, aiagencies.eu, aisuperior, Goodfirms).",
    ],
    "These programmes plausibly generate warm introductions and brand recall among exactly the "
    "privately-owned, M&A-active mid-cap and tech-growth segments this report's ICP analysis "
    "identifies as best-supported \u2014 but whether they convert measurably into new paid "
    "engagements is not observable from outside and is carried forward as a Focused Outside-In "
    "Inquiry.")
doc.add_paragraph().paragraph_format.space_after = Pt(2)

# AI Discoverability theme
p1 = new_paragraph(doc, space_before=6, space_after=4, keep_with_next=True)
add_run(p1, "AI answer-engine discoverability for the categories Deloitte CE competes in", size=16, color=NAVY_TEXT, bold=True)
p2 = new_paragraph(doc, space_before=0, space_after=6, line_spacing=1.15, keep_with_next=True)
add_run(p2, "A live test was run to see whether Deloitte surfaces as a clear, differentiated "
            "answer when a buyer asks the kinds of category, problem, and comparison questions "
            "its CZ/CE practice competes on \u2014 without naming Deloitte or any firm in the "
            "queries. This is a genuine live API test of a generative AI model in web-search-"
            "enabled mode, not a simulation or a general-search proxy, and is reported as an API "
            "test of that model, not as a test of any consumer chat product.",
        size=8, color=INK)
add_paired_column_table(doc, "EVIDENCE AND INTERPRETATION", "COMMERCIAL IMPLICATION / MEANINGFUL UNKNOWN",
    [
        "Test date December 4, 2026. Provider: Anthropic API. Model: claude-sonnet-5. Mode: live "
        "web search (the tool reported real-time search queries and retrieved sources, not "
        "model-knowledge-only recall).",
        "Query 1 (coordinated audit/tax/compliance program across Czech, Slovak, Polish, and "
        "Hungarian subsidiaries) answered with a generic \u201cBig Four (Deloitte, PwC, EY, or "
        "KPMG)\u201d recommendation, then differentiated within the category by naming \u201cPwC and "
        "Deloitte\u201d as having \u201cthe largest CEE manufacturing/automotive client bases,\u201d "
        "EY as \u201cstrong on tax structuring,\u201d and KPMG as strong with \u201cmid-market and "
        "family-owned manufacturing groups\u201d \u2014 a four-way tie rather than a clear leader.",
        "Query 2 (CSRD sustainability reporting across Central European subsidiaries) named "
        "Deloitte first and most specifically, citing its \u201cCentral Europe Benchmark Report\u201d "
        "on CSRD/ESRS as giving it \u201carguably the most visible region-specific CSRD research and "
        "benchmarking presence,\u201d alongside PwC's \u201cformally structured CEE sustainability "
        "team\u201d and a mid-market alternative (Grant Thornton).",
        "Query 3 (financial due diligence and valuation advisors for a Prague-based M&A deal) "
        "answered with a five-tier market structure (Big Four, mid-tier international networks, "
        "local Czech boutiques, specialist valuation firms, investment banks) in which Deloitte "
        "appeared only inside the undifferentiated \u201cBig Four\u201d tier, with \u201cPwC and "
        "Deloitte\u201d again named together as having \u201cthe largest CEE deal advisory teams.\u201d",
    ],
    "Deloitte's strongest, most specific AI-surfaced showing was on CSRD/sustainability reporting "
    "\u2014 plausibly reflecting its own published regional CSRD benchmark research \u2014 while on "
    "audit/tax and M&A due diligence, the two categories this report's ICP analysis identifies as "
    "core to Deloitte CE's actual buyer base, it surfaced only as one of an undifferentiated "
    "four-firm set, typically mentioned alongside or after PwC. This is a three-query, single-"
    "provider, single-session test; it cannot establish ranking stability across repeated queries, "
    "share of voice at scale, or how a second independent answer engine would behave, and is "
    "flagged as such rather than treated as a definitive verdict.")
doc.add_paragraph().paragraph_format.space_after = Pt(2)

add_theme(doc,
    "Employer-brand signal diverges between platforms, and at least one headline statistic does "
    "not withstand an internal-consistency check",
    "Across platforms, Deloitte CE reads as a strong global employer but a more moderate one on "
    "the Czech-specific signal, and one widely surfaced Glassdoor count is itself evidence of the "
    "limits of taking review-platform statistics at face value.",
    "EVIDENCE AND INTERPRETATION", "QUALIFICATION",
    "Glassdoor's 4.1-of-5, 179-review rating for \u201cDeloitte Czech Republic\u201d exceeds its "
    "cited industry benchmark, but a separately indexed \u201cDeloitte Reviews in Prague\u201d page "
    "reports 112,738 reviews \u2014 a number implausible relative to any credible Czech or CE-wide "
    "headcount and most likely an artifact of a broader, non-Prague-specific index. Atmoskop.cz's "
    "directly fetched category breakdown for the same employer, drawn from a much smaller, more "
    "locally-grounded 86-respondent base, shows notably more moderate scores on manager trust "
    "(68%), salary satisfaction (64%), and work-life balance (66%).",
    "This qualifies, rather than contradicts, the brand-vs-proof theme above: large, aggregated "
    "international platforms can both read more favorably and carry real data-quality issues "
    "compared to a smaller, locally-calibrated one; the more moderate Atmoskop scores are a "
    "plausible, more locally-grounded signal worth validating internally, while the inflated Prague "
    "review count is a caution against citing platform numbers without checking them.")

doc.add_page_break()

# ---------------------------------------------------------------------------
# SECTION IV - DETAILED ICP ANALYSIS
# ---------------------------------------------------------------------------

add_section_heading(doc, "IV", "IV", "DETAILED ICP ANALYSIS",
    "What does a structured, dimension-by-dimension read of the evidence show about buyer fit, "
    "targeting, and exclusion?")

doc.add_paragraph().paragraph_format.space_after = Pt(2)

p_sub = new_paragraph(doc, space_before=6, space_after=4, keep_with_next=True)
add_run(p_sub, "Targetable ICP", size=16, color=NAVY_TEXT, bold=True)

targetable_rows = [
    ("Company/account profile", "Large or audit-mandated Czech/Slovak corporates, multinational "
        "subsidiaries, public-sector bodies, and privately-owned Czech mid-caps \u2014 not "
        "early-stage, micro, or digitally-sourced SMB buyers"),
    ("Directional size", "Likely hundreds to thousands of employees on the buyer side; Deloitte's "
        "own Czech/Slovak practice is estimated at roughly 1,353 professionals (Atmoskop.cz) across "
        "offices including Prague, Brno, Ostrava, Hradec Kr\u00e1lov\u00e9, and others"),
    ("Proof-led priority clusters", "None strongly evidenced with named clients; the one detailed "
        "public case study anonymizes its own client"),
    ("Mechanism-led adjacent clusters", "Statutory-audit-mandated entities, active M&A "
        "participants, the self-selected Best Managed Companies cohort (35 companies in 2025), "
        "and the \u010cesk\u00e1 elita top-100 Czech-owned-company ranking"),
    ("Geography", "Prague (HQ, Churchill I, Italsk\u00e1 2581/67), with additional Czech offices; "
        "Slovak coverage under the same cz-sk practice; regional delivery spans 19 CE territories, "
        "soon to be nested inside a larger 16-firm Deloitte EMEA structure (effective 1 June 2026)"),
    ("Operating characteristics", "Multi-entity legal structure (Advisory, Audit, BPS, Cz Services) "
        "typical of Big Four independence-rule compliance"),
    ("Technographic context", "Alliances disclosed with AWS, Google, Oracle, NVIDIA, Salesforce, "
        "and SAP, suggesting large-scale ERP/cloud/AI implementation capability, though "
        "Czech-specific named deployments are not evidenced beyond one anonymized case study"),
    ("Primary functional center", "Audit, tax, and financial/M&A advisory, based on the volume and "
        "specificity of locally-authored content (M&A Index, CFO Survey, Best Managed Companies, "
        "\u010cesk\u00e1 elita); consulting/technology delivery is claimed but less evidenced "
        "locally"),
    ("Likely buying/influencing roles", "CFO, Head of Tax, General Counsel, audit committee, "
        "procurement/RFP evaluators, and family-business owners for Deloitte Private \u2014 not a "
        "head of digital/growth sourcing vendors from online directories or an AI assistant"),
    ("High-value triggers", "Approaching statutory audit tender or auditor rotation, an active M&A "
        "process, a large transformation programme, a CSRD/ESRS reporting obligation, or interest "
        "in Best Managed Companies / \u010cesk\u00e1 elita recognition"),
    ("Externally observable account cues", "Companies named in Deloitte's own Best Managed "
        "Companies or \u010cesk\u00e1 elita lists, companies involved in Czech M&A transactions "
        "Deloitte's M&A Index tracks, or companies disclosed as Deloitte audit clients in their own "
        "annual reports"),
    ("What requires discovery", "Actual named client roster and engagement economics, true "
        "consolidated Czech headcount/revenue across all local entities, and win-rate against PwC/"
        "EY/KPMG in competitive RFPs"),
]
add_default_table(doc, ["TARGETING DIMENSION", "BEST-SUPPORTED OUTSIDE-IN VIEW"],
                   targetable_rows, [1.9, CONTENT_WIDTH - 1.9])

doc.add_paragraph().paragraph_format.space_after = Pt(4)

p_sub2 = new_paragraph(doc, space_before=6, space_after=4, keep_with_next=True)
add_run(p_sub2, "Structural ICP", size=16, color=NAVY_TEXT, bold=True)

structural_rows = [
    ("Filter", "Buyer requires a statutory auditor subject to EU periodic-rotation rules or "
        "cross-border audit consistency", "Strongly matches Deloitte CE's evidenced core service "
        "line and regional network structure"),
    ("Strong Fit Indicator", "Buyer is a mid-to-large privately-owned Czech company seeking "
        "credibility signaling via a recognized management-quality or valuation ranking", "Matches "
        "the Best Managed Companies programme's demonstrated 35-company 2025 cohort and the "
        "\u010cesk\u00e1 elita top-100 ranking's earned-media pattern"),
    ("Contextual Characteristic", "Buyer is a multinational entering or already operating in CEE "
        "and wants one advisory network across multiple countries", "Consistent with Deloitte CE's "
        "19-territory regional structure, though not a determinative fit signal on its own, and "
        "subject to change as the firm is absorbed into the larger EMEA structure"),
    ("Weak Proxy", "Buyer is attracted mainly by the global \u201cDeloitte\u201d brand name without "
        "a specific CZ-evidenced need (audit mandate, M&A event, RFP)", "A weak signal of fit "
        "because, per this report's findings, little Czech-specific public proof exists to validate "
        "delivery quality independent of the brand itself, and the firm does not surface as a clear "
        "differentiated answer in AI-assisted research"),
]
add_default_table(doc, ["CLASSIFICATION", "ICP JUDGMENT", "WHAT IT MEANS"],
                   structural_rows, [1.15, 2.35, CONTENT_WIDTH - 1.15 - 2.35], bold_cols=2)

doc.add_paragraph().paragraph_format.space_after = Pt(4)

p_sub3 = new_paragraph(doc, space_before=6, space_after=4, keep_with_next=True)
add_run(p_sub3, "Priority and Actionability", size=16, color=NAVY_TEXT, bold=True)

priority_rows = [
    ("Czechia Best Managed Companies and \u010cesk\u00e1 elita programmes", "Strongest, most "
        "current evidence of working, locally-authored brand-building mechanisms actively reaching "
        "the privately-owned mid-cap and large-Czech-owned-company segments"),
    ("Quarterly M&A Index and annual CFO Survey", "Demonstrates ongoing thought-leadership "
        "investment and direct access to the Czech deal-advisory and finance-leadership ecosystem"),
    ("Multi-entity legal structure", "A compliance feature a buyer should understand (which entity "
        "performs audit versus advisory work) rather than assume is a single undifferentiated "
        "\u201cDeloitte Czechia\u201d"),
    ("Thin-to-absent presence as a clear, differentiated answer in AI-assisted research", "Lowest-"
        "cost, highest-leverage gap to close if net-new (non-incumbent) client acquisition via "
        "AI-assisted buyer research is a genuine growth priority"),
    ("Pending EMEA consolidation (effective 1 June 2026)", "A near-term governance change whose "
        "effect on local GTM investment, decision rights, and brand presentation is not yet "
        "publicly documented in detail and is worth monitoring"),
]
add_default_table(doc, ["PRIORITY SIGNAL", "OUTSIDE-IN IMPLICATION"],
                   priority_rows, [3.1, CONTENT_WIDTH - 3.1])

doc.add_paragraph().paragraph_format.space_after = Pt(4)

p_sub4 = new_paragraph(doc, space_before=6, space_after=4, keep_with_next=True)
add_run(p_sub4, "Buying System", size=16, color=NAVY_TEXT, bold=True)

buying_rows = [
    ("Problem owner", "CFO, Head of Tax, General Counsel, or audit committee chair at a large "
        "corporate or public-sector body, based on apparent buyer roles"),
    ("Economic role", "Procurement/RFP function at larger organizations; the founder/owner directly "
        "for Deloitte Private family-business engagements"),
    ("Operational participants", "In-house finance, tax, and legal teams managing the engagement; "
        "audit committees for statutory audit relationships specifically"),
    ("Technical/integration participants", "IT and enterprise-architecture teams for ERP/cloud/AI "
        "engagements, engaging Deloitte's Engineering, AI & Data and Enterprise Technology & "
        "Performance service lines where evidenced"),
    ("Likely first-contact roles", "Partner-level relationship holder, RFP coordinator, or a "
        "referral from an existing audit/tax relationship"),
    ("Urgency drivers", "Statutory audit deadlines and EU auditor-rotation mandates, an active deal "
        "timeline, a CSRD reporting deadline, or a board-level transformation mandate"),
    ("Buying posture", "Formal, procurement- or relationship-driven, consistent with a global "
        "professional-services brand serving large, risk-averse institutional buyers"),
    ("Discovery boundary", "Public evidence cannot establish actual deal size, RFP win rates, sales "
        "cycle length, or whether digital/AI engagements are won via existing relationships or "
        "genuine new-logo acquisition"),
]
add_default_table(doc, ["BUYING-SYSTEM DIMENSION", "BEST-SUPPORTED OUTSIDE-IN VIEW"],
                   buying_rows, [1.9, CONTENT_WIDTH - 1.9])

doc.add_paragraph().paragraph_format.space_after = Pt(4)

p_sub5 = new_paragraph(doc, space_before=6, space_after=4, keep_with_next=True)
add_run(p_sub5, "Negative Fit / Exclusions", size=16, color=NAVY_TEXT, bold=True)

negative_rows = [
    ("Strong Exclusion", "Pre-revenue startups, micro-businesses, and any buyer whose budget or "
        "procurement process cannot accommodate Big Four pricing and formal engagement structures"),
    ("Soft Disqualifier", "Buyers who weight independent, review-rich curated directories (Clutch, "
        "Sortlist, DesignRush) heavily in vendor selection, where Deloitte has limited visible "
        "presence relative to boutique competitors"),
    ("Timing Exclusion", "Buyers needing an immediately reference-checkable, named Czech case study "
        "for a specific digital/AI use case today, given the thinness of public proof located"),
    ("Adoption/Implementation Barrier", "Buyers seeking a single, legally unified Czech "
        "counterparty rather than navigating which of several Deloitte Czech entities performs "
        "which service"),
    ("Superficially Attractive Weak Fit", "A buyer attracted by the Deloitte name alone, without a "
        "specific Czech-evidenced trigger (audit mandate, M&A event, RFP), may find less "
        "differentiated public proof of local delivery quality than the brand implies, and may find "
        "the firm surfaces only as one of an undifferentiated \u201cBig Four\u201d set in AI-"
        "assisted research"),
    ("Capability-Dependent Risk", "Buyers assuming uniform capability across all CE countries "
        "without confirming which services are delivered locally in Czechia versus from a regional "
        "or shared-services hub, a question made more pressing by the pending EMEA consolidation"),
]
add_default_table(doc, ["NEGATIVE-FIT TYPE", "OUTSIDE-IN IMPLICATION"],
                   negative_rows, [1.9, CONTENT_WIDTH - 1.9])

doc.add_paragraph().paragraph_format.space_after = Pt(4)

add_gold_bar_box(doc, "MATERIAL UNCERTAINTY",
    "The load-bearing claim this ICP analysis rests on \u2014 that Deloitte CE's Czech business is "
    "won predominantly through RFP, auditor-mandate, and relationship channels rather than organic, "
    "directory, or AI-assisted discovery \u2014 is inferred from the near-total absence of Czech-"
    "specific named-client proof and from Deloitte's thin, undifferentiated showing across three "
    "live AI-answer-engine test queries; no single source directly confirms how Deloitte CE's "
    "Czech new-business pipeline is actually generated. Likewise, the claim that legal-entity "
    "fragmentation is a compliance feature rather than an organizational weakness is a plausible, "
    "industry-consistent inference, not a confirmed fact from Deloitte's own disclosures, and the "
    "characterization of the pending Deloitte EMEA consolidation's effect on Deloitte CE's local "
    "go-to-market autonomy rests entirely on Deloitte's own pre-launch press materials, since the "
    "change had not yet taken effect at the time of writing.", tint=TINT_BLUE)

doc.add_page_break()

# ---------------------------------------------------------------------------
# SECTION V - AREAS FOR FOCUSED INQUIRY
# ---------------------------------------------------------------------------

add_section_heading(doc, "V", "V", "AREAS FOR FOCUSED INQUIRY",
    "Which internal validations would most change the targeting, closability, or post-sale-"
    "quality judgments already made?")

doc.add_paragraph().paragraph_format.space_after = Pt(2)

def add_inquiry(doc, headline, why_text, q_label, v_label, q_body, v_body):
    p1 = new_paragraph(doc, space_before=6, space_after=4, keep_with_next=True)
    add_run(p1, headline, size=16, color=NAVY_TEXT, bold=True)
    p2 = new_paragraph(doc, space_before=0, space_after=6, line_spacing=1.15, keep_with_next=True)
    add_run(p2, "Why it may matter. " + why_text, size=8, color=INK)
    add_paired_column_table(doc, q_label, v_label, q_body, v_body)
    doc.add_paragraph().paragraph_format.space_after = Pt(2)

add_inquiry(doc,
    "What is Deloitte CE's actual total Czech/Slovak headcount and revenue across all legal "
    "entities, broken down by service line?",
    "Without a reconciled figure, internal strategy conversations risk anchoring on whichever "
    "third-party estimate (100\u2013199 at one entity, roughly 1,353 at the Prague address, or a "
    "CE-wide 12,000+) happens to be cited, each of which describes a different scope.",
    "COMMERCIAL QUESTION", "INTERNAL VALIDATION NEEDED",
    "What are the combined headcount and revenue of Deloitte Advisory s.r.o., Deloitte Audit "
    "s.r.o., Deloitte BPS a.s., and Deloitte Cz Services s.r.o., by service line (Audit, Tax, "
    "Consulting, Financial Advisory)?",
    "Internal consolidated financial and headcount reporting, reconciled against the public "
    "entity-level filings this report cites")

add_inquiry(doc,
    "How much new (non-renewal) Czech/Slovak business arrives via formal RFP versus relationship/"
    "referral versus inbound web, directory, or AI-assisted discovery?",
    "This report's central hypothesis \u2014 that Deloitte CE's Czech GTM runs on incumbency and "
    "relationships rather than discoverability \u2014 is inferred from absence-of-evidence, not "
    "confirmed; the actual channel mix determines whether the AI-discoverability gap in Finding 5 "
    "is worth closing.",
    "COMMERCIAL QUESTION", "INTERNAL VALIDATION NEEDED",
    "Of new client engagements signed in the past 12\u201324 months, what share originated from a "
    "competitive RFP, an existing relationship/referral, or inbound interest traceable to web, "
    "directory, or AI-assistant-driven discovery?",
    "Business-development/CRM pipeline-source data reviewed against the channel hypothesis in this "
    "report")

add_inquiry(doc,
    "Is Deloitte CE's thin, undifferentiated showing in AI-answer-engine research a deliberate GTM "
    "choice, or an unaddressed gap, and does it vary meaningfully by service line?",
    "If digital/AI advisory, CSRD, or mid-market M&A work is a genuine growth priority for Deloitte "
    "CE, the gap identified in Finding 5 is closable at relatively low cost (structured content, "
    "named case studies, authoritative benchmark publishing of the kind that already appears to "
    "work for the CSRD query) compared to the cost of losing net-new, non-incumbent mandates to "
    "competitors or categories that already surface more specifically.",
    "COMMERCIAL QUESTION", "INTERNAL VALIDATION NEEDED",
    "Does Deloitte CE's practice leadership currently prioritize net-new client acquisition in "
    "Czechia for digital/AI and mid-market M&A work, or does it primarily extend existing audit/"
    "consulting relationships into that work, and can the apparent CSRD-query success be "
    "replicated deliberately in other service lines?",
    "Practice leadership's own growth-strategy documentation, compared against actual published "
    "benchmark content and AI-test performance by service line")

add_inquiry(doc,
    "What explains the gap between Glassdoor's strong 4.1-of-5 international rating and "
    "Atmoskop.cz's more moderate local category scores, and is the 112,738-review Prague figure a "
    "data artifact that should be corrected or clarified?",
    "If the Atmoskop gap reflects a real difference in how junior/mid-level Czech staff experience "
    "the firm versus how a broader international population rates it, it is a locally-actionable "
    "employer-brand and retention signal that a globally-aggregated (and in one instance apparently "
    "miscounted) rating would mask.",
    "COMMERCIAL QUESTION", "INTERNAL VALIDATION NEEDED",
    "Do internal engagement-survey results for Czech staff specifically align more closely with "
    "Glassdoor's international reading or Atmoskop's more moderate local one, and what does "
    "Glassdoor's own review count for the Prague/Czech Republic filters actually represent?",
    "Internal Czech-specific employee-engagement survey data, compared against both external "
    "platforms' category breakdowns, plus a direct inquiry to Glassdoor about the Prague review "
    "count discrepancy")

add_inquiry(doc,
    "Does the Czechia Best Managed Companies or \u010cesk\u00e1 elita programme generate "
    "measurable new paid engagements, or function purely as brand and goodwill marketing, and how "
    "will the pending Deloitte EMEA consolidation affect continued investment in these CE-specific "
    "programmes?",
    "This report identifies these programmes as Deloitte CE's strongest evidenced locally-authored "
    "brand mechanisms; knowing whether they convert to revenue, and whether they will survive "
    "unchanged inside a larger, 16-firm EMEA structure effective June 2026, would determine whether "
    "they merit continued or expanded investment relative to other GTM channels.",
    "COMMERCIAL QUESTION", "INTERNAL VALIDATION NEEDED",
    "What share of the 35 companies recognized in the 2025 Best Managed Companies cohort (and "
    "prior cohorts) became or remained paying Deloitte clients within 12 months of recognition, and "
    "has EMEA-level leadership confirmed continued funding for CE-specific programmes post-"
    "consolidation?",
    "Internal client-relationship data cross-referenced against the public list of award "
    "recipients, plus internal confirmation of post-consolidation programme funding")

doc.add_page_break()

# ---------------------------------------------------------------------------
# SECTION VI - RESEARCH SCOPE AND SOURCES
# ---------------------------------------------------------------------------

add_section_heading(doc, "VI", "VI", "RESEARCH SCOPE AND SOURCES",
    "What was actually examined, how was evidence treated, and where are the limits of this "
    "analysis?")

doc.add_paragraph().paragraph_format.space_after = Pt(4)

add_label_column_table(doc, [
    ("SOURCES REVIEWED", "32 unique source pages/artifacts reviewed, plus three live AI-answer-"
        "engine discoverability test queries"),
    ("EVIDENCE CATEGORIES", "company-controlled materials; customer/partner evidence; analyst "
        "and market context; independent reviews and third-party validation; competitors and "
        "alternatives; other independent third-party evidence"),
])

doc.add_paragraph().paragraph_format.space_after = Pt(6)

scope_t = make_table(doc, 1, 3, CONTENT_WIDTH)
w = CONTENT_WIDTH / 3
set_col_widths(scope_t, [w, w, w])
cells = scope_t.rows[0].cells
scope_content = [
    ("RESEARCH SCOPE", "Public web research covering Deloitte's cz-sk and ce (Central Europe) "
        "sites, Deloitte's EMEA press materials on the pending firm consolidation, independent "
        "business-registry and employer-review platforms, trade press, competitor Czech sites, "
        "independent directory listings, and three live AI-answer-engine discoverability test "
        "queries conducted December 4, 2026."),
    ("EVIDENCE TREATMENT", "Claims are tagged by how obtained: live-fetched-today (Deloitte's "
        "cz-sk and ce site pages including legal-info and facts-and-figures pages, Atmoskop.cz "
        "profile and statistics pages, Deloitte EMEA press release, Czech Business Review "
        "articles, dReport homepage) or snippet-only (Glassdoor detail pages and Helgi Library/"
        "ceskadata.cz entity-financial figures \u2014 blocked by anti-bot access restrictions at "
        "fetch time, cited via their indexed search snippets instead). Any claim resting solely on "
        "a snippet-only source is hedged in the finding/theme using it."),
    ("IMPORTANT LIMITATIONS", "No single authoritative source reconciles Deloitte's total Czech "
        "headcount or revenue across its roughly four legal entities \u2014 treated as a finding, "
        "not papered over. The AI-discoverability theme reflects a three-query, single-provider, "
        "single-session test and cannot establish ranking stability, share of voice at scale, or "
        "how a second independent answer engine would behave. The Deloitte EMEA consolidation's "
        "practical effect on Deloitte CE's local go-to-market has not yet occurred at the time of "
        "writing and is sourced entirely to Deloitte's own pre-launch announcements."),
]
for i, (label, body) in enumerate(scope_content):
    c = cells[i]
    shade_cell(c, TINT_PALE)
    set_cell_margins(c, 4, 4, 4, 4)
    p = c.paragraphs[0]
    p.paragraph_format.space_after = Pt(3)
    add_run(p, label, size=8, color=BLUE_MID, bold=True)
    p2 = c.add_paragraph()
    p2.paragraph_format.space_after = Pt(0)
    add_run(p2, body, size=8, color=INK, bold=False)
set_table_horizontal_borders(scope_t)
set_table_keep_together(scope_t)

doc.add_paragraph().paragraph_format.space_after = Pt(6)

p_cspe = new_paragraph(doc, space_before=6, space_after=4, keep_with_next=True)
add_run(p_cspe, "Changes Since Prior Edition", size=16, color=NAVY_TEXT, bold=True)
p_cspe2 = new_paragraph(doc, space_before=0, space_after=6, line_spacing=1.15)
add_run(p_cspe2, "December 4, 2026. A prior build script and rendered report for this same target "
                 "(Deloitte_CE_Prague_Comprehensive_Outside-In_GTM_Perspective, both .docx and "
                 ".pdf) were found in the working directory. Per the requester's explicit "
                 "instruction to ignore any and all previous report versions, that prior artifact "
                 "was not opened as a source of claims, not used as a reconciliation baseline, and "
                 "not treated as evidence of any kind \u2014 this edition was built from "
                 "independently gathered public evidence dated December 4, 2026, and its factual "
                 "claims were verified directly against live sources rather than carried forward. "
                 "One genuinely new development, confirmed independently today, is material enough "
                 "to flag regardless of any prior edition: Deloitte announced on 23 February 2026 "
                 "that Deloitte Central Europe will become one of 16 \u201cparticipating firms\u201d "
                 "in a newly unified Deloitte EMEA entity, effective 1 June 2026 \u2014 a regional "
                 "governance consolidation that postdates, and could not have been reflected in, "
                 "any earlier analysis of Deloitte CE's standalone go-to-market structure.",
        size=8, color=INK)

p_ms = new_paragraph(doc, space_before=6, space_after=4, keep_with_next=True)
add_run(p_ms, "Material Sources", size=16, color=NAVY_TEXT, bold=True)


def add_source_group(doc, group_label, sources):
    p = new_paragraph(doc, space_before=4, space_after=2, keep_with_next=True)
    add_run(p, group_label, size=8, color=BLUE_MID, bold=True)
    if sources is None:
        p2 = new_paragraph(doc, space_before=0, space_after=4)
        add_run(p2, "No qualifying independent source was located for this category in the "
                    "public record.", size=8, color=INK)
        return
    t = make_table(doc, len(sources), 2, CONTENT_WIDTH)
    set_col_widths(t, [3.6, CONTENT_WIDTH - 3.6])
    for i, (label, url) in enumerate(sources):
        tint = TINT_BLUE if i % 2 == 0 else TINT_PALE
        c0, c1 = t.rows[i].cells
        shade_cell(c0, tint)
        shade_cell(c1, tint)
        set_cell_margins(c0, 4, 4, 4, 4)
        set_cell_margins(c1, 4, 4, 4, 4)
        p0 = c0.paragraphs[0]; p0.paragraph_format.space_after = Pt(0)
        add_run(p0, label, size=8, color=NAVY_TEXT, bold=False)
        p1 = c1.paragraphs[0]; p1.paragraph_format.space_after = Pt(0)
        add_hyperlink(p1, url, url, size=8, color=BLUE_MID, bold=False, underline=True)
    set_table_horizontal_borders(t)
    set_table_keep_together(t)
    doc.add_paragraph().paragraph_format.space_after = Pt(4)


hdr_t = make_table(doc, 1, 2, CONTENT_WIDTH)
set_col_widths(hdr_t, [3.6, CONTENT_WIDTH - 3.6])
c0, c1 = hdr_t.rows[0].cells
shade_cell(c0, NAVY_FILL_HEX)
shade_cell(c1, NAVY_FILL_HEX)
set_cell_margins(c0, 4, 4, 4, 4)
set_cell_margins(c1, 4, 4, 4, 4)
p0 = c0.paragraphs[0]; p0.paragraph_format.space_after = Pt(0)
add_run(p0, "Sources", size=8, color=WHITE, bold=True)
p1 = c1.paragraphs[0]; p1.paragraph_format.space_after = Pt(0)
set_table_horizontal_borders(hdr_t)
set_table_keep_together(hdr_t)

doc.add_paragraph().paragraph_format.space_after = Pt(2)

company_sources = [
    ("Deloitte cz-sk \u2014 homepage", "https://www.deloitte.com/cz-sk/en.html"),
    ("Deloitte cz-sk \u2014 Legal information (Czech entities)", "https://www.deloitte.com/cz-sk/en/legal/legal-info.html"),
    ("Deloitte cz-sk \u2014 Case Study: Google Looker implementation", "https://www.deloitte.com/cz-sk/en/services/consulting/blogs/google-looker-modern-reporting.html"),
    ("Deloitte cz-sk \u2014 Czechia Best Managed Companies 2025", "https://www.deloitte.com/cz-sk/en/mnaport/articles/best-managed-companies-2025.html"),
    ("Deloitte cz-sk \u2014 Case studies collection", "https://www.deloitte.com/cz-sk/en/what-we-do/case-studies-collection.html"),
    ("Deloitte CE \u2014 Central Europe homepage", "https://www.deloitte.com/ce/en.html"),
    ("Deloitte CE \u2014 Our markets", "https://www.deloitte.com/ce/en/about/story/our-markets.html"),
    ("Deloitte CE \u2014 Central Europe Leaders", "https://www.deloitte.com/ce/en/about/people/profiles/central-europe-leaders.html"),
    ("Deloitte CE \u2014 Technology Fast 50", "https://www.deloitte.com/ce/en/issues/work/technology-fast-50.html"),
    ("Deloitte CE \u2014 Central Europe CFO Survey", "https://www.deloitte.com/ce/en/services/consulting/about/ce-cfo-survey.html"),
    ("Deloitte EMEA \u2014 press release: launch of an EMEA firm", "https://www.deloitte.com/emea/en/press-room/deloitte-announces-the-launch-of-an-emea-firm.html"),
    ("Deloitte \u2014 Tomasz Konik, CEO profile (CE site)", "https://www.deloitte.com/ce/en/about/people/profiles.tomasz-konik%2B8b5dfb0f.html"),
    ("dReport \u2014 Deloitte Czech Republic publication hub", "https://www.dreport.cz/"),
]
add_source_group(doc, "Company-controlled materials", company_sources)

customer_sources = [
    ("Seznam Zpr\u00e1vy \u2014 \u010cesk\u00e1 elita 2025 ranking (with Deloitte)", "https://www.seznamzpravy.cz/clanek/ekonomika-firmy-ceska-elita-2025-zebricek-nejhodnotnejsich-ceskych-firem-290923"),
    ("tvd.cz \u2014 TVD recognized as Best Managed Company 2025", "https://www.tvd.cz/certifikace/czech-best-managed-companies-2025"),
    ("Servisbal \u2014 Best Managed Companies 2025 award announcement", "https://www.servisbal.cz/ziskali-jsme-oceneni-czech-best-managed-companies-2025/"),
]
add_source_group(doc, "Customer/partner evidence", customer_sources)

analyst_sources = [
    ("Czech Business Review \u2014 15 Leading Consulting Firms in the Czech Republic", "https://czechbusinessreview.com/consulting/top-consulting-firms-czech-republic"),
    ("Czech Business Review \u2014 The Big Four and Beyond: How Prague Became CEE's Consulting Hub", "https://czechbusinessreview.com/consulting/big-four-prague-cee-consulting-hub"),
    ("Consultancy.eu \u2014 Deloitte brings EMEA firms together to form \u20ac20 billion integrated business", "https://www.consultancy.eu/news/13295/deloitte-brings-emea-firms-together-to-form-20-billion-integrated-business"),
    ("Annual Report Deloitte Netherlands \u2014 Integrated Annual Report 2025-2026, Roles and Responsibilities", "https://annualreport.deloitte.nl/annual-report-20252026/roles-and-responsibilities"),
]
add_source_group(doc, "Analyst and market context", analyst_sources)

reviews_sources = [
    ("Glassdoor \u2014 Deloitte Reviews in Czech Republic", "https://www.glassdoor.com/Reviews/Deloitte-Czech-Republic-Reviews-EI_IE2763.0,8_IL.9,23_IN77.htm"),
    ("Glassdoor \u2014 Deloitte Reviews in Prague", "https://www.glassdoor.ca/Reviews/Deloitte-Prague-Reviews-EI_IE2763.0,8_IL.9,15.htm"),
    ("Atmoskop.cz \u2014 Deloitte, employer profile and statistics", "https://www.atmoskop.cz/en/nazory-na-zamestnavatele/75541-deloitte/statistika"),
    ("EMIS \u2014 Deloitte Cz Services S.R.O. company profile", "https://www.emis.com/php/company-profile/CZ/Deloitte_Cz_Services_SRO_en_9424881.html"),
    ("EMIS \u2014 Deloitte Advisory S.R.O. company profile", "https://www.emis.com/php/company-profile/CZ/Deloitte_Advisory_SRO_en_2437014.html"),
    ("Helgi Library \u2014 Deloitte CZ Services total revenue", "https://www.helgilibrary.com/companies/deloitte-cz-services/sales"),
    ("ceskadata.cz \u2014 Deloitte BPS a.s. company and financial record", "https://ceskadata.cz/27160831"),
]
add_source_group(doc, "Independent reviews and third-party validation", reviews_sources)

competitor_sources = [
    ("EY \u2014 EY in the Czech Republic", "https://www.ey.com/en_cz/people/ey-czech-republic"),
    ("PwC Czech Republic \u2014 About us", "https://www.pwc.com/cz/en/o-nas.html"),
    ("KPMG Czech Republic \u2014 homepage", "https://kpmg.com/cz/en.html"),
    ("Czech Business Review \u2014 selected consulting-firm comparison table", "https://czechbusinessreview.com/consulting/top-consulting-firms-czech-republic"),
    ("DesignRush \u2014 Top AI Development Companies in Prague", "https://www.designrush.com/agency/ai-companies/cz/prague"),
    ("aisuperior \u2014 Top 18 AI Agencies in Prague (2026)", "https://aisuperior.com/ai-agencies-in-prague-czech-republic/"),
]
add_source_group(doc, "Competitors and alternatives", competitor_sources)

other_sources = [
    ("Cyprus Company Data \u2014 Deloitte Central Europe Holdings Limited (HE84799)", "https://cypruscompanydata.com/deloitte-central-europe-holdings-limited-84799/"),
    ("rejstrik-firem.kurzy.cz \u2014 Deloitte Advisory s.r.o. business-registry extract", "https://rejstrik-firem.kurzy.cz/27582167/deloitte-advisory-sro/"),
    ("Ask-answer-engine test \u2014 Query 1: coordinated audit/tax/compliance, CZ/SK/PL/HU subsidiaries", "https://www.deloitte.com/cz-sk/en.html"),
    ("Ask-answer-engine test \u2014 Query 2: CSRD sustainability reporting, Central European subsidiaries", "https://www.deloitte.com/pl/pl/services/audit-assurance/research/Strengthening-the-Connection-Sustainability-and-Finance-Auditors-perspective-on-the-2025-ESRS-reports-in-Central-Europe.html"),
    ("Ask-answer-engine test \u2014 Query 3: financial due diligence/valuation advisors, Prague M&A deal", "https://www2.deloitte.com/cz/en/pages/finance/solutions/cze-finance-sluzby-pri-fuzich-a-akvizicich.html"),
]
add_source_group(doc, "Other independent third-party evidence", other_sources)

doc.add_page_break()

# ---------------------------------------------------------------------------
# CLOSING CTA PAGE
# ---------------------------------------------------------------------------

cta_t = make_table(doc, 2, 1, CONTENT_WIDTH)
set_col_widths(cta_t, [CONTENT_WIDTH])
# This is the only single-column table in the document; measured directly
# against the rendered PDF, Word positions a lone full-width single-column
# table exactly 6.0pt to the left of where every multi-column CONTENT_WIDTH
# table lands (confirmed: 33.96pt vs 39.96pt left edge, same width) -- a
# positioning quirk specific to single-column tables, not a sizing error.
# Nudge it right by that measured amount so its edges match every other
# content box and the header rule above it.
set_table_indent(cta_t, 6.0)
clear_table_borders(cta_t)

row1 = cta_t.rows[0]
set_row_height_atleast(row1, 36.25)
cell1 = row1.cells[0]
shade_cell(cell1, NAVY_FILL_HEX)
set_cell_margins(cell1, 6, 4, 6, 4)
set_cell_vertical_alignment(cell1, 'center')
p1 = cell1.paragraphs[0]
p1.paragraph_format.space_after = Pt(2)
add_run(p1, "CONTINUE THE CONVERSATION", size=9, color=BLUE_LIGHT, bold=False)
p1b = cell1.add_paragraph()
p1b.paragraph_format.space_after = Pt(0)
add_run(p1b, "Let's discuss which of the Section V inquiries would most change how you read "
             "Deloitte CE's current Czech/Slovak market standing.", size=10, color=WHITE, bold=True)

row2 = cta_t.rows[1]
set_row_height_atleast(row2, 22.25)
cell2 = row2.cells[0]
shade_cell(cell2, NAVY_FILL_HEX)
set_cell_margins(cell2, 4, 4, 4, 4)
set_cell_vertical_alignment(cell2, 'center')

inner = cell2.add_table(rows=1, cols=3)
inner.autofit = False
colw = CONTENT_WIDTH / 3
for c in inner.columns:
    c.width = Inches(colw)
ic0, ic1, ic2 = inner.rows[0].cells
for ic in (ic0, ic1, ic2):
    shade_cell(ic, NAVY_FILL_HEX)
    clear_table_borders(inner)
    set_cell_margins(ic, 0, 0, 0, 0)
    ic.width = Inches(colw)

p_e = ic0.paragraphs[0]
add_run(p_e, ANALYST_EMAIL, size=8, color=BLUE_LIGHT, bold=True)

p_l = ic1.paragraphs[0]
add_run(p_l, ANALYST_LINKEDIN, size=8, color=BLUE_LIGHT, bold=True)

p_w = ic2.paragraphs[0]
p_w.alignment = WD_ALIGN_PARAGRAPH.RIGHT
p_w.paragraph_format.right_indent = Pt(15)
add_run(p_w, "Web ", size=8, color=WHITE, bold=True)
add_run(p_w, "7.0", size=8, color=GOLD, bold=True)

set_table_keep_together(cta_t)

print("Closing CTA complete")

# ---------------------------------------------------------------------------
# FINAL SAVE
# ---------------------------------------------------------------------------

OUT_NAME = "Deloitte_CE_Prague_Comprehensive_Outside-In_GTM_Perspective"
doc.save(OUT_NAME + ".docx")
print("Saved final document: " + OUT_NAME + ".docx")
