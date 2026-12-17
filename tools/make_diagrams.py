"""Генерация диаграмм: PNG (Graphviz/matplotlib) и редактируемые файлы .drawio для draw.io.
Запуск: python tools/make_diagrams.py  ->  docs/diagrams/
"""
import pathlib
import subprocess
from xml.sax.saxutils import escape

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt

root = pathlib.Path(__file__).resolve().parent.parent
out = root / "docs/diagrams"
out.mkdir(parents=True, exist_ok=True)
FONT = "DejaVu Sans"

# ----------------------------------------------------------------- ER-диаграмма
TABLES = {
    "roles": ["PK id", "name"],
    "users": ["PK id", "login", "password_hash", "FK role_id", "is_active"],
    "readers": ["PK id", "FK user_id", "card_no", "full_name", "phone", "email", "qr_token", "registered_at"],
    "authors": ["PK id", "full_name"],
    "books": ["PK id", "isbn", "title", "FK author_id", "year"],
    "copies": ["PK id", "FK book_id", "inventory_no", "barcode", "status"],
    "loans": ["PK id", "FK copy_id", "FK reader_id", "issued_at", "due_at", "returned_at", "renewals", "FK issued_by"],
    "reservations": ["PK id", "FK copy_id", "FK reader_id", "created_at", "expires_at", "status"],
    "fines": ["PK id", "FK loan_id", "days_overdue", "amount_kop", "calculated_at", "paid"],
    "notifications": ["PK id", "FK reader_id", "kind", "message", "created_at", "sent", "dedupe_key"],
    "settings": ["PK key", "value"],
    "audit_log": ["PK id", "at", "user_id", "action", "details"],
}
# (родитель, потомок, «потомок необязателен»: 1:0..1 вместо 1:N)
RELS = [
    ("roles", "users", False), ("users", "readers", True), ("authors", "books", False),
    ("books", "copies", False), ("copies", "loans", False), ("readers", "loans", False),
    ("copies", "reservations", False), ("readers", "reservations", False),
    ("loans", "fines", True), ("readers", "notifications", False), ("users", "loans", False),
]


def er_png():
    lines = ['digraph ER {', f'graph [rankdir=LR, splines=true, nodesep=0.5, ranksep=1.1, fontname="{FONT}"];',
             f'node [shape=plaintext, fontname="{FONT}", fontsize=10];', f'edge [fontname="{FONT}", fontsize=9];']
    for t, cols in TABLES.items():
        rows = "".join(
            f'<TR><TD ALIGN="LEFT">{"<B>" if c.startswith("PK") else ""}{c}{"</B>" if c.startswith("PK") else ""}</TD></TR>'
            for c in cols)
        lines.append(f'{t} [label=<<TABLE BORDER="1" CELLBORDER="0" CELLSPACING="0" CELLPADDING="3">'
                     f'<TR><TD BGCOLOR="#d9e2f3"><B>{t}</B></TD></TR>{rows}</TABLE>>];')
    for p, ch, opt in RELS:
        tail = "teetee"
        lines.append(f'{p} -> {ch} [dir=both, arrowtail={tail}, arrowhead={"teeodot" if opt else "crowodot"}];')
    lines.append("}")
    (out / "er.dot").write_text("\n".join(lines), encoding="utf-8")
    subprocess.run(["dot", "-Tpng", "-Gdpi=150", str(out / "er.dot"), "-o", str(out / "er.png")], check=True)
    (out / "er.dot").unlink()


# ------------------------------------------------------------------- Use Case
ACTORS = {"Читатель": ["Просмотр каталога", "Бронирование книги", "Просмотр QR-формуляра", "Продление срока", "Просмотр уведомлений"],
          "Библиотекарь": ["Просмотр каталога", "Выдача книги", "Приём возврата", "Расчёт задолженности и пени",
                           "Выгрузка отчётов", "Управление каталогом"],
          "Администратор": ["Управление пользователями", "Выгрузка отчётов", "Управление каталогом"]}
CASES = []
for lst in ACTORS.values():
    for u in lst:
        if u not in CASES:
            CASES.append(u)
CASES.append("Автоматические уведомления")


def usecase_png():
    L = ['digraph UC {', f'graph [rankdir=LR, fontname="{FONT}", nodesep=0.3, ranksep=2];',
         f'node [fontname="{FONT}", fontsize=11]; edge [arrowhead=none];']
    for a in ACTORS:
        L.append(f'"{a}" [shape=box, style="rounded,filled", fillcolor="#fff2cc"];')
    L.append(f'subgraph cluster_s {{ label="Система «Электронный читательский формуляр»"; fontname="{FONT}"; style=rounded;')
    for u in CASES:
        L.append(f'"{u}" [shape=ellipse];')
    L.append("}")
    for a, lst in ACTORS.items():
        for u in lst:
            L.append(f'"{a}" -> "{u}";')
    L.append('"Автоматические уведомления" -> "Читатель" [style=dashed, arrowhead=open, label="  отправка"];')
    L.append("}")
    (out / "uc.dot").write_text("\n".join(L), encoding="utf-8")
    subprocess.run(["dot", "-Tpng", "-Gdpi=150", str(out / "uc.dot"), "-o", str(out / "usecase.png")], check=True)
    (out / "uc.dot").unlink()


# ------------------------------------------------------------------ Sequence
LIFELINES = ["Библиотекарь", "Форма (Desktop)", "LoanService", "SQLite"]
MSGS = [  # (от, к, текст, пунктир)
    (0, 1, "Ввод билета/QR и штрихкода, «Выдать»", False),
    (1, 2, "Issue(actor, reader, barcode)", False),
    (2, 2, "Rbac.Require(IssueReturn)", False),
    (2, 3, "Поиск читателя и экземпляра", False),
    (3, 2, "id читателя, id экземпляра", True),
    (2, 3, "Проверка просрочек читателя", False),
    (2, 3, "BEGIN; INSERT INTO loans", False),
    (3, 3, "Триггеры: проверка, статус «выдан», журнал", False),
    (3, 2, "id выдачи / ошибка ограничения", True),
    (2, 1, "loanId или DomainException", True),
    (1, 0, "«Выдача оформлена» / сообщение об ошибке", True),
]


def sequence_png():
    fig, ax = plt.subplots(figsize=(11, 7.5))
    xs = [1.2, 3.9, 6.6, 9.3]
    top, step = 9.2, 0.75
    ax.set_xlim(0, 10.6); ax.set_ylim(0.2, 10)
    ax.axis("off")
    for x, name in zip(xs, LIFELINES):
        ax.text(x, top + 0.45, name, ha="center", va="center", fontsize=10, fontweight="bold",
                bbox=dict(boxstyle="round", fc="#d9e2f3", ec="black"))
        ax.plot([x, x], [0.4, top + 0.1], color="gray", lw=1, ls="--")
    for i, (a, b, text, dashed) in enumerate(MSGS):
        y = top - 0.5 - i * step
        ls = "--" if dashed else "-"
        if a == b:
            x = xs[a]
            ax.plot([x, x + 0.5, x + 0.5], [y, y, y - 0.3], color="black", lw=1)
            ax.annotate("", xy=(x, y - 0.3), xytext=(x + 0.5, y - 0.3), arrowprops=dict(arrowstyle="->"))
            ax.text(x + 0.6, y - 0.1, text, fontsize=8.5, va="center")
        else:
            ax.annotate("", xy=(xs[b], y), xytext=(xs[a], y), arrowprops=dict(arrowstyle="->", ls=ls))
            ax.text((xs[a] + xs[b]) / 2, y + 0.12, f"{i + 1}. {text}", fontsize=8.5, ha="center", va="bottom")
    fig.savefig(out / "sequence.png", dpi=150, bbox_inches="tight")
    plt.close(fig)


# ------------------------------------------------------------------ .drawio
def mx(cells):
    return ('<mxfile host="app.diagrams.net"><diagram name="Page-1"><mxGraphModel dx="1200" dy="800" grid="1" gridSize="10" '
            'page="1" pageWidth="1654" pageHeight="1169"><root><mxCell id="0"/><mxCell id="1" parent="0"/>'
            + "".join(cells) + "</root></mxGraphModel></diagram></mxfile>")


def er_drawio():
    pos = {"roles": (40, 40), "users": (40, 200), "readers": (330, 200), "authors": (40, 480), "books": (40, 620),
           "copies": (330, 560), "loans": (620, 330), "reservations": (620, 640), "fines": (930, 330),
           "notifications": (930, 560), "settings": (930, 40), "audit_log": (930, 800)}
    cells, ids = [], {}
    n = 2
    for t, cols in TABLES.items():
        x, y = pos[t]
        h = 26 + 20 * len(cols)
        ids[t] = f"t{n}"
        cells.append(f'<mxCell id="t{n}" value="{t}" style="swimlane;fontStyle=1;childLayout=stackLayout;horizontal=1;startSize=26;'
                     f'fillColor=#dae8fc;strokeColor=#6c8ebf;horizontalStack=0;resizeParent=1;resizeLast=0;collapsible=0;" '
                     f'vertex="1" parent="1"><mxGeometry x="{x}" y="{y}" width="200" height="{h}" as="geometry"/></mxCell>')
        n += 1
        for i, c in enumerate(cols):
            style = "text;align=left;verticalAlign=middle;spacingLeft=4;" + ("fontStyle=1;" if c.startswith("PK") else "")
            cells.append(f'<mxCell id="c{n}" value="{escape(c)}" style="{style}" vertex="1" parent="{ids[t]}">'
                         f'<mxGeometry y="{26 + 20 * i}" width="200" height="20" as="geometry"/></mxCell>')
            n += 1
    for p, ch, opt in RELS:
        start = "ERzeroToOne" if opt else "ERmandOne"
        cells.append(f'<mxCell id="e{n}" style="edgeStyle=entityRelationEdgeStyle;fontSize=12;html=1;endArrow=ERzeroToMany;'
                     f'startArrow={"ERmandOne" if not opt else "ERmandOne"};endFill=0;startFill=0;" edge="1" parent="1" '
                     f'source="{ids[p]}" target="{ids[ch]}"><mxGeometry relative="1" as="geometry"/></mxCell>')
        n += 1
    (out / "er.drawio").write_text(mx(cells), encoding="utf-8")


def usecase_drawio():
    cells, n = [], 2
    actor_ids, case_ids = {}, {}
    for i, a in enumerate(ACTORS):
        actor_ids[a] = f"a{n}"
        cells.append(f'<mxCell id="a{n}" value="{a}" style="shape=umlActor;verticalLabelPosition=bottom;verticalAlign=top;html=1;" '
                     f'vertex="1" parent="1"><mxGeometry x="40" y="{80 + i * 260}" width="40" height="80" as="geometry"/></mxCell>')
        n += 1
    cells.append(f'<mxCell id="sys" value="Система «Электронный читательский формуляр»" style="rounded=0;whiteSpace=wrap;html=1;fillColor=none;verticalAlign=top;fontStyle=1;" '
                 f'vertex="1" parent="1"><mxGeometry x="260" y="20" width="360" height="{40 + 60 * len(CASES)}" as="geometry"/></mxCell>')
    for i, u in enumerate(CASES):
        case_ids[u] = f"u{n}"
        cells.append(f'<mxCell id="u{n}" value="{u}" style="ellipse;whiteSpace=wrap;html=1;" vertex="1" parent="1">'
                     f'<mxGeometry x="320" y="{50 + i * 60}" width="240" height="50" as="geometry"/></mxCell>')
        n += 1
    for a, lst in ACTORS.items():
        for u in lst:
            cells.append(f'<mxCell id="l{n}" style="endArrow=none;html=1;" edge="1" parent="1" source="{actor_ids[a]}" target="{case_ids[u]}">'
                         f'<mxGeometry relative="1" as="geometry"/></mxCell>')
            n += 1
    (out / "usecase.drawio").write_text(mx(cells), encoding="utf-8")


def sequence_drawio():
    xs = [100, 300, 500, 700]
    cells, n = [], 2
    for x, name in zip(xs, LIFELINES):
        cells.append(f'<mxCell id="p{n}" value="{name}" style="shape=umlLifeline;perimeter=lifelinePerimeter;whiteSpace=wrap;html=1;'
                     f'container=0;collapsible=0;recursiveResize=0;outlineConnect=0;" vertex="1" parent="1">'
                     f'<mxGeometry x="{x - 50}" y="30" width="100" height="{120 + 50 * len(MSGS)}" as="geometry"/></mxCell>')
        n += 1
    for i, (a, b, text, dashed) in enumerate(MSGS):
        y = 130 + i * 50
        style = "html=1;verticalAlign=bottom;endArrow=block;" + ("dashed=1;" if dashed else "")
        if a == b:
            pts = f'<Array as="points"><mxPoint x="{xs[a] + 50}" y="{y}"/><mxPoint x="{xs[a] + 50}" y="{y + 25}"/></Array>'
            src, dst = (xs[a], y), (xs[a], y + 25)
        else:
            pts, src, dst = "", (xs[a], y), (xs[b], y)
        cells.append(f'<mxCell id="m{n}" value="{i + 1}. {escape(text)}" style="{style}" edge="1" parent="1"><mxGeometry relative="1" as="geometry">'
                     f'<mxPoint x="{src[0]}" y="{src[1]}" as="sourcePoint"/><mxPoint x="{dst[0]}" y="{dst[1]}" as="targetPoint"/>{pts}</mxGeometry></mxCell>')
        n += 1
    (out / "sequence.drawio").write_text(mx(cells), encoding="utf-8")


if __name__ == "__main__":
    er_png(); usecase_png(); sequence_png()
    er_drawio(); usecase_drawio(); sequence_drawio()
    print(sorted(p.name for p in out.iterdir()))
