"""Покрытие по ВЕТВЯМ с порогами (project-cycle): ядро >= 90 %, весь код без окон >= 80 %.

    py -3.13 tools/coverage.py            # прогнать тесты с coverlet и проверить пороги
    py -3.13 tools/coverage.py --report   # только разобрать готовый coverage/coverage.cobertura.xml

Ядро - PcInfo.Core, «без окон» - PcInfo.Core + PcInfo.Platform + логика окон PcInfo.App.ViewModels (ревью 30.10, Б5:
она тоже код без окон - выбор датчика, пороги, запуск и отмена тестов). Окна и рисование (Views, Controls, MainWindow)
проверяют законы вида по нарисованному, процент по ним не гоним. Поддельные источники (Core/Demo) и обвязка настоящих
источников (ViewModels/RealServices.cs) исключены. Итог пишется в coverage/summary.md (лежит в репо).
Запуск 20 настоящих окон (Kind=Launch) здесь не гоняется - он идёт отдельным шагом.
"""
import os
import re
import subprocess
import sys
import xml.etree.ElementTree as ET

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
XML = os.path.join(ROOT, "coverage", "coverage.cobertura.xml")
CORE_MIN = 90.0
NOWIN_MIN = 80.0


def run_tests():
    os.makedirs(os.path.join(ROOT, "coverage"), exist_ok=True)
    cmd = [
        "dotnet", "test", os.path.join(ROOT, "tests", "PcInfo.Tests"), "--nologo", "-c", "Debug",
        "--filter", os.environ.get("PCINFO_COV_FILTER", "Kind!=Launch&Kind!=Perf"),  # Perf - замеры времени: под покрытием код в разы медленнее,
        "/p:CollectCoverage=true",
        "/p:CoverletOutputFormat=cobertura",
        "/p:CoverletOutput=" + os.path.join(ROOT, "coverage") + os.sep,
        "/p:Include=[PcInfo.Core]*%2c[PcInfo.Platform]*%2c[PcInfo]PcInfo.App.ViewModels.*",
        "/p:ExcludeByFile=**/Demo/*.cs%2c**/RealServices.cs",
    ]
    r = subprocess.run(cmd, cwd=ROOT)
    if r.returncode != 0:
        print("тесты не прошли - покрытие не считается")
        sys.exit(r.returncode)


def branches(package):
    """(покрыто, всего) ветвей пакета по строкам с condition-coverage."""
    covered = total = 0
    for line in package.iter("line"):
        if line.get("branch") != "True":
            continue
        m = re.search(r"\((\d+)/(\d+)\)", line.get("condition-coverage", ""))
        if m:
            covered += int(m.group(1))
            total += int(m.group(2))
    return covered, total


def report():
    if not os.path.exists(XML):
        print("нет " + XML)
        sys.exit(2)
    tree = ET.parse(XML)
    stats = {}
    for p in tree.getroot().iter("package"):
        stats[p.get("name")] = branches(p)
    core = stats.get("PcInfo.Core", (0, 0))
    plat = stats.get("PcInfo.Platform", (0, 0))
    vms = stats.get("PcInfo", (0, 0))
    nowin = (core[0] + plat[0] + vms[0], core[1] + plat[1] + vms[1])

    def pct(c):
        return 100.0 * c[0] / c[1] if c[1] else 0.0

    rows = [
        ("Ядро (PcInfo.Core)", core, CORE_MIN),
        ("Источники Windows (PcInfo.Platform)", plat, None),
        ("Логика окон (PcInfo.App.ViewModels)", vms, None),
        ("Весь код без окон (Core + Platform + ViewModels)", nowin, NOWIN_MIN),
    ]
    lines = ["# Покрытие по ветвям", "", "Считает `tools/coverage.py` (coverlet, cobertura). Поддельные источники `Core/Demo` исключены.", "",
             "| Часть | Ветвей покрыто | Процент | Порог |", "|---|---|---|---|"]
    ok = True
    for name, c, need in rows:
        p = pct(c)
        lines.append(f"| {name} | {c[0]} из {c[1]} | {p:.1f} % | {'>= ' + str(int(need)) + ' %' if need else '-'} |")
        if need and p < need:
            ok = False
    # Классы с самым низким покрытием - чтобы видно было, куда смотреть.
    worst = []
    for c in tree.getroot().iter("class"):
        cov, tot = branches(c)
        if tot >= 6:
            worst.append((cov / tot, c.get("name"), cov, tot))
    worst.sort()
    lines += ["", "Меньше всего покрыто (классы от 6 ветвей):", ""]
    for r, name, cov, tot in worst[:8]:
        lines.append(f"- {name}: {cov} из {tot} ({100 * r:.0f} %)")
    text = "\n".join(lines) + "\n"
    with open(os.path.join(ROOT, "coverage", "summary.md"), "w", encoding="utf-8", newline="\n") as f:
        f.write(text)
    print(text)
    if not ok:
        print("ПОРОГ НЕ ДОСТИГНУТ")
        sys.exit(1)


if __name__ == "__main__":
    if "--report" not in sys.argv:
        run_tests()
    report()
