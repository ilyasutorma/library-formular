"""Мини-библиотека оформления документов по ГОСТ 7.32-2017 / ГОСТ 2.105-2019 на python-docx.
Поля 30/10/20/20 мм, Times New Roman 14, интервал 1,5, абзацный отступ 1,25 см, нумерация внизу по центру,
титульный лист без номера, подписи «Рисунок N –» и «Таблица N –», статическое содержание с номерами страниц.
"""
import copy
import pathlib
import re
import shutil
import subprocess
import tempfile

from docx import Document
from docx.enum.table import WD_TABLE_ALIGNMENT
from docx.enum.text import WD_ALIGN_PARAGRAPH, WD_COLOR_INDEX, WD_TAB_ALIGNMENT, WD_TAB_LEADER, WD_LINE_SPACING
from docx.oxml import OxmlElement
from docx.oxml.ns import qn
from docx.shared import Cm, Pt

FONT = "Times New Roman"
INDENT = Cm(1.25)


def _font(run, size=14, bold=None, italic=None, name=FONT):
    run.font.name = name
    run.font.size = Pt(size)
    r = run._element.get_or_add_rPr()
    rf = r.find(qn("w:rFonts"))
    if rf is None:
        rf = OxmlElement("w:rFonts")
        r.append(rf)
    for a in ("w:ascii", "w:hAnsi", "w:cs", "w:eastAsia"):
        rf.set(qn(a), name)
    if bold is not None:
        run.bold = bold
    if italic is not None:
        run.italic = italic


class GostDoc:
    def __init__(self, page_numbers=True):
        self.page_numbers = page_numbers
        self.d = Document()
        self.fig = self.tab = self.lst = 0
        self.headings = []        # (уровень, текст) для содержания
        self.toc_pages = {}       # текст -> страница
        self.keys = {}            # текст заголовка -> строка для поиска в PDF
        self._setup()

    # ---------------------------------------------------------- базовая настройка
    def _setup(self):
        s = self.d.sections[0]
        s.page_width, s.page_height = Cm(21), Cm(29.7)
        s.left_margin, s.right_margin, s.top_margin, s.bottom_margin = Cm(3), Cm(1), Cm(2), Cm(2)
        s.different_first_page_header_footer = True
        st = self.d.styles["Normal"]
        st.font.name, st.font.size = FONT, Pt(14)
        st.element.rPr.rFonts.set(qn("w:eastAsia"), FONT)
        pf = st.paragraph_format
        pf.line_spacing = 1.5
        pf.space_before = pf.space_after = Pt(0)
        pf.first_line_indent = INDENT
        pf.alignment = WD_ALIGN_PARAGRAPH.JUSTIFY
        pf.widow_control = True
        if not self.page_numbers:
            return
        # номер страницы по центру внизу
        fp = s.footer.paragraphs[0]
        fp.alignment = WD_ALIGN_PARAGRAPH.CENTER
        fp.paragraph_format.first_line_indent = 0
        run = fp.add_run()
        _font(run, 14)
        for t, txt in (("begin", None), (None, "PAGE"), ("end", None)):
            if t:
                e = OxmlElement("w:fldChar")
                e.set(qn("w:fldCharType"), t)
            else:
                e = OxmlElement("w:instrText")
                e.set(qn("xml:space"), "preserve")
                e.text = txt
            run._element.append(e)

    def _par(self, text="", align=None, indent=True, bold=False, size=14, spacing=None,
             before=0, after=0, keep_next=False, page_break=False, italic=False):
        p = self.d.add_paragraph()
        pf = p.paragraph_format
        if align is not None:
            pf.alignment = align
        pf.first_line_indent = INDENT if indent else Cm(0)
        pf.space_before, pf.space_after = Pt(before), Pt(after)
        if spacing:
            pf.line_spacing = spacing
        pf.keep_with_next = keep_next
        pf.page_break_before = page_break
        if text:
            self._runs(p, text, size, bold, italic)
        return p

    def _runs(self, p, text, size=14, bold=False, italic=False):
        """Фрагменты в [[...]] подсвечиваются жёлтым: это места, которые студент заполняет сам."""
        for part in re.split(r"(\[\[.*?\]\])", text):
            if not part:
                continue
            r = p.add_run(part[2:-2] if part.startswith("[[") else part)
            _font(r, size, bold, italic)
            if part.startswith("[["):
                r.font.highlight_color = WD_COLOR_INDEX.YELLOW

    # ---------------------------------------------------------- титул
    def title_page(self, lines):
        """lines: список (текст, жирный, пробел_после_pt, выравнивание: 'c' | 'l')."""
        for text, bold, after, al in lines:
            self._par(text, WD_ALIGN_PARAGRAPH.CENTER if al == "c" else WD_ALIGN_PARAGRAPH.LEFT,
                      indent=False, bold=bold, spacing=1.15, after=after)

    # ---------------------------------------------------------- заголовки
    def struct(self, text, toc=True):
        """Структурный элемент: СОДЕРЖАНИЕ, ВВЕДЕНИЕ, ЗАКЛЮЧЕНИЕ... - по центру, прописными, без номера."""
        self._par(text.upper(), WD_ALIGN_PARAGRAPH.CENTER, indent=False, bold=True, after=14, keep_next=True, page_break=True)
        if toc:
            self.headings.append((1, text.upper()))

    def sec(self, text):
        self._par(text.upper(), WD_ALIGN_PARAGRAPH.LEFT, bold=True, after=14, keep_next=True, page_break=True)
        self.headings.append((1, text.upper()))

    def sub(self, text):
        self._par(text, WD_ALIGN_PARAGRAPH.LEFT, bold=True, before=14, after=14, keep_next=True)
        self.headings.append((2, text))

    def sub3(self, text):
        """Заголовок третьего уровня (в содержание не включается)."""
        self._par(text, WD_ALIGN_PARAGRAPH.LEFT, bold=True, before=10, after=10, keep_next=True)

    def appendix(self, letter, title):
        self._par(f"ПРИЛОЖЕНИЕ {letter}", WD_ALIGN_PARAGRAPH.CENTER, indent=False, bold=True, keep_next=True, page_break=True)
        self._par("(обязательное)", WD_ALIGN_PARAGRAPH.CENTER, indent=False, keep_next=True)
        self._par(title, WD_ALIGN_PARAGRAPH.CENTER, indent=False, bold=True, after=14, keep_next=True)
        self.headings.append((1, f"ПРИЛОЖЕНИЕ {letter} {title}"))
        self.keys[f"ПРИЛОЖЕНИЕ {letter} {title}"] = f"ПРИЛОЖЕНИЕ {letter} (ОБЯЗАТЕЛЬНОЕ)"

    # ---------------------------------------------------------- текст
    def p(self, text):
        self._par(text)

    def items(self, lst):
        """Маркированный список через тире (ГОСТ 2.105: перечисления)."""
        for i, t in enumerate(lst):
            end = "." if i == len(lst) - 1 else ";"
            self._par("– " + t.rstrip(".;") + end)

    def numbered(self, lst):
        for i, t in enumerate(lst, 1):
            self._par(f"{i}) " + t.rstrip(".;") + ("." if i == len(lst) else ";"))

    # ---------------------------------------------------------- рисунки, таблицы, листинги
    def figure(self, path, caption, width_cm=15.5):
        self.fig += 1
        p = self._par(align=WD_ALIGN_PARAGRAPH.CENTER, indent=False, keep_next=True, spacing=1.0, before=6)
        p.add_run().add_picture(str(path), width=Cm(width_cm))
        self._par(f"Рисунок {self.fig} – {caption}", WD_ALIGN_PARAGRAPH.CENTER, indent=False, after=12, spacing=1.0)

    def placeholder(self, what, caption):
        """Рамка под скриншот, который студент делает сам (я не могу запустить Visual Studio, Postman и т.д.)."""
        self.fig += 1
        t = self.d.add_table(rows=1, cols=1)
        t.style = "Table Grid"
        t.alignment = WD_TABLE_ALIGNMENT.CENTER
        c = t.rows[0].cells[0]
        c.width = Cm(15)
        p = c.paragraphs[0]
        p.paragraph_format.first_line_indent = Cm(0)
        p.paragraph_format.alignment = WD_ALIGN_PARAGRAPH.CENTER
        p.paragraph_format.line_spacing = 1.0
        p.paragraph_format.space_before = p.paragraph_format.space_after = Pt(40)
        self._runs(p, f"[[ВСТАВЬТЕ СКРИНШОТ: {what}]]", 12)
        self._par(f"Рисунок {self.fig} – {caption}", WD_ALIGN_PARAGRAPH.CENTER, indent=False, after=12, before=6, spacing=1.0)

    def table(self, caption, header, rows, widths, size=12, align_left_cols=None):
        self.tab += 1
        self._par(f"Таблица {self.tab} – {caption}", WD_ALIGN_PARAGRAPH.LEFT, indent=False, keep_next=True, spacing=1.0, before=6, after=6)
        t = self.d.add_table(rows=1, cols=len(header))
        t.style = "Table Grid"
        t.alignment = WD_TABLE_ALIGNMENT.CENTER
        t.autofit = False

        def fill(cells, values, bold):
            for c, w, v in zip(cells, widths, values):
                c.width = Cm(w)
                p = c.paragraphs[0]
                p.paragraph_format.first_line_indent = Cm(0)
                p.paragraph_format.line_spacing = 1.0
                p.paragraph_format.alignment = WD_ALIGN_PARAGRAPH.CENTER if bold else WD_ALIGN_PARAGRAPH.LEFT
                self._runs(p, str(v), size, bold)

        for col, w in zip(t.columns, widths):
            col.width = Cm(w)
        fill(t.rows[0].cells, header, True)
        trPr = t.rows[0]._tr.get_or_add_trPr()
        h = OxmlElement("w:tblHeader")
        h.set(qn("w:val"), "true")
        trPr.append(h)
        for r in rows:
            row = t.add_row()
            fill(row.cells, r, False)
            cs = OxmlElement("w:cantSplit")
            row._tr.get_or_add_trPr().append(cs)
        self._par("", indent=False, spacing=1.0)

    def listing(self, caption, code, size=9):
        self.lst += 1
        self._par(f"Листинг {self.lst} – {caption}", WD_ALIGN_PARAGRAPH.LEFT, indent=False, keep_next=True, spacing=1.0, before=6, after=6)
        for line in code.rstrip("\n").split("\n"):
            p = self._par(align=WD_ALIGN_PARAGRAPH.LEFT, indent=False, spacing=1.0)
            r = p.add_run(line if line else " ")
            _font(r, size, name="Courier New")
        self._par("", indent=False, spacing=1.0)

    # ---------------------------------------------------------- содержание (статическое, 2 прохода)
    def toc_placeholder(self):
        """Метка, на место которой вставится содержание."""
        self.struct("Содержание", toc=False)
        self._toc_anchor = self.d.add_paragraph()   # сюда вставим строки позже
        self._toc_anchor.paragraph_format.first_line_indent = Cm(0)

    def _build_toc(self, rows):
        anchor = self._toc_anchor
        for level, text in rows:
            page = self.toc_pages.get(text, "")
            p = self.d.add_paragraph()
            pf = p.paragraph_format
            pf.first_line_indent = Cm(0)
            pf.left_indent = Cm(0 if level == 1 else 0.75)
            pf.line_spacing = 1.15
            pf.space_after = Pt(3)
            pf.alignment = WD_ALIGN_PARAGRAPH.LEFT
            pf.tab_stops.add_tab_stop(Cm(17), WD_TAB_ALIGNMENT.RIGHT, WD_TAB_LEADER.DOTS)
            short = text if level == 2 or len(text) < 70 else text
            r = p.add_run(f"{short}\t{page}")
            _font(r, 14)
            anchor._p.addprevious(p._p)

    # ---------------------------------------------------------- сохранение
    def save(self, path):
        """Двухпроходная сборка: 1) без номеров, 2) PDF -> страницы заголовков -> финальный файл."""
        path = pathlib.Path(path)
        rows = [h for h in self.headings if h[1] != "СОДЕРЖАНИЕ"]
        self._build_toc(rows)
        self.d.save(path)
        for _ in range(2):   # второй проход стабилизирует номера, если содержание заняло другое число страниц
            pages = self._find_pages(path, rows)
            if pages == self.toc_pages:
                break
            self.toc_pages = pages
            # пересобираем содержание: удаляем старые строки и вставляем заново
            self._rebuild_toc(rows)
            self.d.save(path)
        return path

    def _rebuild_toc(self, rows):
        anchor = self._toc_anchor._p
        prev = anchor.getprevious()
        n = len(rows)
        for _ in range(n):
            prev2 = prev.getprevious()
            prev.getparent().remove(prev)
            prev = prev2
        self._build_toc(rows)

    def _find_pages(self, path, rows):
        tmp = pathlib.Path(tempfile.mkdtemp())
        subprocess.run(["soffice", "--headless", "--convert-to", "pdf", "--outdir", str(tmp), str(path)],
                       check=True, capture_output=True, timeout=240)
        pdf = tmp / (path.stem + ".pdf")
        txt = subprocess.run(["pdftotext", "-layout", str(pdf), "-"], capture_output=True, text=True).stdout
        pages = [re.sub(r"\s+", " ", p).upper() for p in txt.split("\f")]
        # страницы содержания пропускаем: ищем, начиная с первой страницы после слова СОДЕРЖАНИЕ-блока
        start = 0
        for i, pg in enumerate(pages):
            if pg.strip().startswith("СОДЕРЖАНИЕ"):
                start = i
        # конец содержания: последняя подряд идущая страница, где много «....»
        j = start
        while j + 1 < len(pages) and pages[j + 1].count(". . .") + pages[j + 1].count("....") > 3:
            j += 1
        result = {}
        for level, text in rows:
            key = re.sub(r"\s+", " ", self.keys.get(text, text)).upper()
            for i in range(j + 1, len(pages)):
                if key in pages[i]:
                    result[text] = i + 1
                    break
        shutil.rmtree(tmp, ignore_errors=True)
        self.pdf_pages = len(pages) - 1
        return result


# ====================================================================== вставка готовых документов
_W = "{http://schemas.openxmlformats.org/wordprocessingml/2006/main}"


def _defaults(src):
    """Размер шрифта и интервалы по умолчанию из docDefaults исходного документа."""
    st = src.styles.element
    dd = st.find(_W + "docDefaults")
    sz, after, line = "22", "200", "276"
    if dd is not None:
        e = dd.find(f"{_W}rPrDefault/{_W}rPr/{_W}sz")
        if e is not None:
            sz = e.get(_W + "val")
        e = dd.find(f"{_W}pPrDefault/{_W}pPr/{_W}spacing")
        if e is not None:
            after, line = e.get(_W + "after", after), e.get(_W + "line", line)
    return sz, after, line


def _materialize(el, sz, after, line):
    """Делает форматирование явным, чтобы вставленный фрагмент не менял вид под стилем нового документа."""
    for p in el.iter(_W + "p"):
        pPr = p.find(_W + "pPr")
        if pPr is None:
            pPr = OxmlElement("w:pPr")
            p.insert(0, pPr)
        sp = pPr.find(_W + "spacing")
        if sp is None:
            sp = OxmlElement("w:spacing")
            pPr.append(sp)
        for k, v in (("after", after), ("line", line)):
            if sp.get(_W + k) is None:
                sp.set(_W + k, v)
        if sp.get(_W + "lineRule") is None:
            sp.set(_W + "lineRule", "auto")
        if sp.get(_W + "before") is None:
            sp.set(_W + "before", "0")
        ind = pPr.find(_W + "ind")
        if ind is None:
            ind = OxmlElement("w:ind")
            pPr.append(ind)
        if ind.get(_W + "firstLine") is None and ind.get(_W + "hanging") is None:
            ind.set(_W + "firstLine", "0")
        if ind.get(_W + "left") is None and ind.get(_W + "start") is None:
            ind.set(_W + "left", "0")
        if pPr.find(_W + "jc") is None:
            jc = OxmlElement("w:jc")
            jc.set(_W + "val", "left")
            pPr.append(jc)
        for r in p.iter(_W + "r"):
            rPr = r.find(_W + "rPr")
            if rPr is None:
                rPr = OxmlElement("w:rPr")
                r.insert(0, rPr)
            if rPr.find(_W + "rFonts") is None:
                rf = OxmlElement("w:rFonts")
                for a in ("ascii", "hAnsi", "cs", "eastAsia"):
                    rf.set(_W + a, FONT)
                rPr.insert(0, rf)
            if rPr.find(_W + "sz") is None:
                e = OxmlElement("w:sz")
                e.set(_W + "val", sz)
                rPr.append(e)
                e = OxmlElement("w:szCs")
                e.set(_W + "val", sz)
                rPr.append(e)


def _append_external(self, path, start=0, end=None, toc_title=None):
    """Добавляет в конец документа содержимое другого .docx со своими полями страницы (отдельный раздел)."""
    src = Document(str(path))
    sb = src.element.body
    kids = [c for c in sb if c.tag != _W + "sectPr"][start:end]
    sect = sb.find(_W + "sectPr")
    sz, after, line = _defaults(src)
    # переносим используемые табличные стили (например, aff0), которых нет в новом документе
    have = {st.get(_W + "styleId") for st in self.d.styles.element.findall(_W + "style")}
    used = {e.get(_W + "val") for k in kids for e in k.iter(_W + "tblStyle")}
    todo = list(used)
    while todo:
        sid = todo.pop()
        if sid in have:
            continue
        for st in src.styles.element.findall(_W + "style"):
            if st.get(_W + "styleId") == sid:
                self.d.styles.element.append(copy.deepcopy(st))
                have.add(sid)
                b = st.find(_W + "basedOn")
                if b is not None:
                    todo.append(b.get(_W + "val"))
    body = self.d.element.body
    cur = body.find(_W + "sectPr")
    # закрываем предыдущий раздел его собственными свойствами
    closer = OxmlElement("w:p")
    pPr = OxmlElement("w:pPr")
    pPr.append(copy.deepcopy(cur))
    closer.append(pPr)
    cur.addprevious(closer)
    for k in kids:
        k = copy.deepcopy(k)
        _materialize(k, sz, after, line)
        cur.addprevious(k)
    # свойства страницы вставленной части становятся свойствами последнего раздела
    for ch in list(cur):
        cur.remove(ch)
    for ch in sect:
        if ch.tag not in (_W + "headerReference", _W + "footerReference", _W + "titlePg"):
            cur.append(copy.deepcopy(ch))
    if toc_title:
        self.headings.append((1, toc_title))


def _save_plain(self, path):
    self.d.save(str(path))
    return pathlib.Path(path)


GostDoc.append_external = _append_external
GostDoc.save_plain = _save_plain
