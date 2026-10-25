# Мутанты

Считает `tools/mutate.py` на копии проекта; без мутантов законы зелёные.

| № | Что сломано | Законы | Итог |
|---|---|---|---|
| 1 | дата: месяц 13 | RawAndUnitsLaws | пойман |
| 2 | двойные пробелы остаются | RawAndUnitsLaws | пойман |
| 3 | «1024 ГБ» без переноса | RawAndUnitsLaws | пойман |
| 4 | неразрывные пробелы в числах | RawAndUnitsLaws | пойман |
| 5 | потоков меньше ядер | HardwareLaws | пойман |
| 6 | Windows 11 по сборке | HardwareLaws | пойман |
| 7 | одинаковые слоты | HardwareLaws | пойман |
| 8 | видеопамять не из реестра драйвера | HardwareLaws | пойман |
| 9 | код JEDEC Samsung | HardwareLaws | пойман |
| 10 | «Unknown» как производитель | HardwareLaws | пойман |
| 11 | ключ монитора с хвостом _0 | HardwareLaws | пойман |
| 12 | ширина режима EDID | EdidLaws | пойман |
| 13 | контрольная сумма EDID | EdidLaws | пойман |
| 14 | серийник EDID в снимке | ReportPrivacyLaws|EdidLaws | пойман |
| 15 | серийники WMI в снимке | ReportPrivacyLaws | пойман |
| 16 | мин/макс после вытеснения | SensorHistoryLaws | пойман |
| 17 | пропавший датчик копится | SensorHistoryLaws | пойман |
| 18 | без гистерезиса | OverheatLaws | пойман |
| 19 | порог не включительно | OverheatLaws | пойман |
| 20 | порядок байт порта | PortTableLaws | пойман |
| 21 | доверие заявленному числу строк | PortTableLaws | пойман |
| 22 | слушающие вперемешку с подключениями | PortTableLaws | пойман |
| 23 | узлы дерева по кругу | DeviceTreeLaws | пойман |
| 24 | HID-коллекции строками | DeviceTreeLaws | пойман |
| 25 | временный файл не удаляется | DiskBenchLaws | пойман |
| 26 | скорость чтения | DiskBenchLaws | пойман |
| 27 | проверка буфера | MemoryBenchLaws | пойман |
| 28 | MAC не ищется | ReportPrivacyLaws | пойман |
| 29 | имя «User» режет подписи | ReportPrivacyLaws | пойман |
| 30 | отчёт без вычистки | ReportPrivacyLaws | пойман |
| 31 | порог без пределов | SettingsLaws | пойман |
| 32 | пустой раздел без пометки | HardwareLaws | пойман |
| 33 | кнопки заголовка на названии в узком окне | ViewLaws | пойман |
| 34 | серая карточка светлой темы | ViewLaws | пойман |

Поймано 34 из 34.
