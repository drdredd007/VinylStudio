"""Optional, read-only view of the exported and loaded Vinyl Studio cards."""
import argparse
import os
from pathlib import Path
import struct
import sys

# pythonw -I omits the script directory. Import the sibling checker by its own path.
sys.path.insert(0, str(Path(__file__).resolve().parent))
import check_catalog as catalog

ERRORS = (catalog.Unavailable, OSError, ValueError, struct.error, RecursionError)
BG, PANEL, FG, DIM, LIME, WARN = "#15191c", "#22282c", "#f7f9fa", "#b2bec7", "#d4fa65", "#ffcb81"


def inspect_installation(vodka, log=None):
    """Keep installed names available when the game isn't running. Never reuse a previous result."""
    path = Path(os.path.abspath(vodka))
    folder = (path if path.is_dir() else path.parent) / "mods" / "VinylStudio"
    try:
        generation, works, _ = catalog.read_export(folder, *catalog.reference())
    except ERRORS as error:
        return [], None, str(error)
    try:
        report = catalog.check(None, log, None, path)
        if report["generation"] != generation:
            raise catalog.Unavailable("The active set changed. Refresh.")
    except ERRORS as error:
        return works, None, str(error)
    return works, report, ""


def rows_for(works, report, ru):
    lookup = {card["id"]: (v, card) for v in (report or {}).get("vehicles", [])
              for card in v["cards"]}
    for work in works:
        status = "На диске" if ru else "On disk"
        tag = "idle"
        if report:
            vehicle, card = lookup.get(work["id"], (None, None))
            if card is None or card["issues"]:
                status, tag = ("Ошибка карточки" if ru else "Card mismatch"), "issue"
            elif vehicle["stock"]["errors"]:
                status, tag = ("Проверить штатные" if ru else "Check stock"), "issue"
            else:
                status, tag = ("В каталоге игры" if ru else "Registered"), "ok"
        yield (work["name"], work["code"], status), tag


def viewer(root, vodka, log, ru):
    import tkinter as tk
    from tkinter import ttk

    def tr(en, rus):
        return rus if ru else en

    root.title(tr("Vinyl Studio  •  Catalogue", "Vinyl Studio  •  Каталог"))
    root.configure(bg=BG)
    root.minsize(630, 408)
    root.geometry("714x450")
    root.columnconfigure(0, weight=1)
    root.rowconfigure(3, weight=1)

    def label(row, text, size, color, bold=False, **kwargs):
        item = tk.Label(root, text=text, bg=BG, fg=color, justify="left", anchor="w",
                        font=("Segoe UI", -size, "bold" if bold else "normal"))
        item.grid(row=row, column=0, columnspan=2, padx=24, sticky="ew", **kwargs)
        return item

    label(0, "VINYL STUDIO    /    VODKA " + catalog.VERSION, 12, LIME, True, pady=(20, 6))
    title = label(1, "", 23, FG, True)
    info = label(2, "", 14, DIM, pady=(3, 16))
    box = tk.Frame(root, bg=PANEL)
    box.grid(row=3, column=0, columnspan=2, padx=24, sticky="nsew")
    style = ttk.Style(root)
    style.theme_use("clam")
    style.configure("Treeview", background=PANEL, fieldbackground=PANEL, foreground=FG, borderwidth=0,
                    bordercolor=PANEL, lightcolor=PANEL, darkcolor=PANEL, font=("Segoe UI", -15), rowheight=34)
    style.map("Treeview", background=[("selected", "#394639")], foreground=[("selected", FG)])
    style.configure("Treeview.Heading", foreground=DIM, background="#2b3237", borderwidth=0,
                    relief="flat", padding=(7, 7), font=("Segoe UI", -13, "bold"))
    style.map("Treeview.Heading", background=[("active", "#2b3237")])
    table = ttk.Treeview(box, show="headings", columns=("name", "vehicle", "status"), height=4)
    for key, text, width in [("name", tr("Design", "Окраска"), 234),
                             ("vehicle", tr("Vehicle", "Модель"), 145),
                             ("status", tr("Status", "Состояние"), 164)]:
        table.heading(key, text=text, anchor="w")
        table.column(key, width=width, minwidth=80)
    for tag, color in [("idle", FG), ("ok", LIME), ("issue", WARN)]:
        table.tag_configure(tag, foreground=color)
    style.configure("Vertical.TScrollbar", troughcolor=PANEL, background="#445056", arrowcolor=FG,
                    bordercolor=PANEL, darkcolor=PANEL, lightcolor=PANEL)
    scroll = ttk.Scrollbar(box, orient="vertical", command=table.yview)
    box.columnconfigure(0, weight=1)
    box.rowconfigure(0, weight=1)
    table.grid(row=0, column=0, sticky="nsew")

    def set_scroll(first, last):
        if float(first) <= 0 and float(last) >= 1:
            scroll.grid_remove()
        else:
            scroll.grid(row=0, column=1, sticky="ns")
        scroll.set(first, last)

    table.configure(yscrollcommand=set_scroll)
    note = label(4, "", 13, DIM, pady=(12, 4))
    note.configure(wraplength=578)
    button = tk.Button(root, text=tr("Refresh", "Обновить"), bg=LIME, fg=BG, activebackground="#e0ffa0",
                       activeforeground=BG, font=("Segoe UI", -14, "bold"), bd=0, padx=20, pady=7, cursor="hand2")
    button.grid(row=5, column=1, padx=24, pady=(4, 18), sticky="e")
    tk.Label(root, text=tr("F5  Refresh     Esc  Close", "F5  Обновить     Esc  Закрыть"), bg=BG, fg=DIM,
             font=("Segoe UI", -13)).grid(row=5, column=0, padx=24, pady=(4, 18), sticky="w")
    root.bind("<Configure>", lambda e: note.configure(wraplength=e.width - 56) if e.widget == root else None)

    def refresh(*_):
        button.configure(state="disabled")
        table.delete(*table.get_children())
        title.configure(text=tr("Checking…", "Идёт проверка…"), fg=FG)
        info.configure(text="")
        note.configure(text="")
        root.update_idletasks()
        works, report, error = inspect_installation(vodka, log)
        for values, tag in rows_for(works, report, ru):
            table.insert("", "end", values=values, tags=(tag,))
        if report:
            state = report["status"] == "registered"
            header = (tr("Registered in the game", "Окраски есть в каталоге игры") if state else
                      tr("Check the loaded catalogue", "В каталоге есть расхождения"))
            title.configure(text=header, fg=FG if state else WARN)
            confirmed = sum(v["stock"]["confirmed"] for v in report["vehicles"])
            expected = sum(v["stock"]["expected"] for v in report["vehicles"])
            info.configure(text=f"PID {report['pid']}     •     " + tr("Designs", "Работ") + f"  {len(works)}     •     "
                           + tr("Stock entries", "Штатные записи") + f"  {confirmed}/{expected}")
            note.configure(text=tr("Registration only. Check preview and price at Vice Auto Customs → "
                                   "Appearance → Customizable Liveries → Vinyl Studio.",
                                   "Здесь проверяется регистрация. Рисунок и цену смотри в «Вайс Авто» → "
                                   "Внешний вид → Изменяемые окраски → Vinyl Studio."))
        else:
            title.configure(text=tr("Game catalogue unavailable", "Каталог игры пока недоступен"), fg=WARN)
            info.configure(text=(tr("Restart after export, load a save and refresh.",
                                    "После экспорта перезапусти игру, загрузи сохранение и нажми «Обновить».") if works
                                 else tr("Check your connection and export in Vinyl Studio.",
                                         "Проверь подключение и публикацию в Vinyl Studio.")))
            inactive = error.startswith(("cannot open this PID for reading (Windows 87)", "PID does not belong"))
            note.configure(text=(tr("No active session found. This list shows the exported set on disk.",
                                    "Активная сессия не найдена. В списке показаны опубликованные работы с диска.")
                                 if inactive else error[:190]))
        button.configure(state="normal")

    button.configure(command=refresh)
    root.bind("<Escape>", lambda *_: root.destroy())
    root.bind("<F5>", refresh)
    root.after_idle(refresh)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--vodka", required=True, type=Path)
    parser.add_argument("--log", type=Path)
    parser.add_argument("--ru", action="store_true")
    args = parser.parse_args()
    import tkinter as tk
    root = tk.Tk()
    viewer(root, args.vodka, args.log, args.ru)
    root.mainloop()


if __name__ == "__main__":
    main()
