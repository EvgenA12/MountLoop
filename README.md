# MountLoop 0.2.7 · Dalamud API 15

Экспериментальная сборка. Проверена компиляция с локальными библиотеками и логика учёта. Полный цикл на сервере не тестировался. Автоматизация нарушает правила FFXIV и может привести к блокировке.

## Установка через Dalamud

Откройте /xlsettings → Experimental → Custom Plugin Repositories. Добавьте ссылку кнопкой + и сохраните настройки.

```text
https://raw.githubusercontent.com/EvgenA12/MountLoop/main/pluginmaster.json
```

В /xlplugins найдите MountLoop и нажмите Install. Нужны Boss Mod Reborn и Rotation Solver Reborn. Если уже загружена локальная версия MountLoop, отключите её перед установкой из репозитория.

## Ручная установка из latest.zip

Последняя сборка доступна в [latest.zip](latest.zip). Архивы отдельных версий находятся в [releases/](releases/).

1. Распакуйте архив в постоянную папку. Оставьте MountLoop.dll и MountLoop.json рядом.
2. В настройках Dalamud откройте Experimental → Dev Plugin Locations. Добавьте полный путь к MountLoop.dll и сохраните настройки.
3. Откройте /xlplugins → Dev Tools → Installed Dev Plugins и включите MountLoop.
4. Загрузите Boss Mod Reborn и Rotation Solver Reborn. Обычный BossMod отключите из-за совпадающих каналов IPC. Локальные версии при разработке — BMR 7.5.8.15 и RSR 7.5.8.18. После обновления клиента проверьте совместимость. Для подхода к сундуку лидеру дополнительно нужен vnavmesh.

## Первый запуск

- Проверьте настройки движения BMR и наличие ротации RSR для своего класса. При запуске MountLoop отключает AI BMR и ротацию RSR, затем проверяет состояние RSR. Выключите другие средства автоматической очереди, бросков и выхода. MountLoop проверяет активность YesAlready и его настройку ContentsFinderConfirmEnabled до подтверждения. Если проверка недоступна, подтвердите вход вручную. Сам YesAlready может подтверждать и другие приглашения независимо от MountLoop. Оставьте обычные правила лута, без Minimum IL и Silence Echo.
- Сформируйте обычную группу. Для автопринятия и боя каждый участник устанавливает и запускает плагин у себя. Лидер не управляет чужими клиентами.
- Откройте /mountloop. Бой выбирает лидер. У участников выбранный бой меняется по заявке лидера даже при закрытом окне и остановленном цикле, если MountLoop загружен. Последний бой сохраняется. Плагин открывает отметки именно этого маунта и заново проверяет коллекцию и сумку своего персонажа. Смена боя сама по себе не включает фарм. Если очередь неоднозначна, выбор происходит по приглашению. Поддерживаются только бои из списка MountLoop. Отметки владельцев хранятся отдельно для каждого маунта на каждом клиенте. Свой маунт или предмет участник проверяет автоматически при выборе боя. Если играете соло, достаточно одного клиента.
- Сначала запускают участники, последним лидер. Через 8 секунд лидер отправляет заявку с Unrestricted Party и без Level Sync. Ожидание регистрации лидером не ограничено по времени. Отсчёт трёх минут начинается при появлении очереди. При появлении Commence этот таймер сбрасывается. Перед подтверждением плагин сверяет ID задания и параметры. Если цикл приостановлен на этапе очереди, нажмите «Продолжить» во время действующего приглашения. Причина паузы записывается в /xllog. При исчезновении заявки без входа цикл ждёт 15 секунд и возвращается к ожиданию. После трёх неудач он переходит на паузу.
- В бою кнопка «Отключить RSR» оставляет управление ротацией игроку до конца Duty, в том числе после вайпа. «Включить RSR Auto» возвращает автоматическую ротацию. В каждом новом заходе MountLoop автоматически включает RSR Auto и BMR AI. Соседняя кнопка управления движением включает или выключает BMR AI через /bmrai on и /bmrai off независимо от RSR. Выбор сохраняется после вайпа и паузы. Оба переключателя доступны и при входе без запуска цикла. Кнопка BMR отслеживает запуск AI через MountLoop.
- В задании плагин запрашивает состояние модуля и пресета через BossMod IPC, управляет AI командой /bmrai и включает Auto через RotationSolverReborn.ChangeOperatingMode. После старта Duty плагин выбирает доступного противника по модулю BMR, а при отсутствии совпадений — единственного врага или противника с однозначно наибольшим запасом HP. Автоатака включается один раз за попытку. Если цель вне дальности, подойдите сами. Прохождение механик зависит от класса, группы, настроек и поддержки боя в BMR.
- После победы лидер пытается открыть доступный сундук рядом. При включённой опции vnavmesh он может подойти к нему. Если навигация недоступна, подойдите сами. В The Great Hunt могут требоваться отдельные взаимодействия.
- При открытом Commence или после подтверждения нажмите «Включить» для одного захода. Проверяются испытание, Unrestricted Party, отсутствие синхронизации и обычные правила добычи. Автопринятие учитывает настройки YesAlready. При отмене приглашения повторной регистрации не будет.
- Внутри поддерживаемого испытания нажмите «Включить» для текущего захода. MountLoop определит бой, включит BMR и RSR и обработает добычу. После выхода повторной регистрации не будет.
- При выборе испытания MountLoop сверяет свою отметку с коллекцией и предметом в сумке. Коллекции других игроков недоступны. Их отметки можно поставить вручную.
- Отдельная галочка для маунта включает Need на недостающего целевого маунта и Pass на уже полученного. При снятой галочке броски за маунтов остаются ручными. Другой неизученный маунт также требует ручного броска.
- В списке «Остальная добыча» доступны Pass (по умолчанию), Greed, Need и «Вручную». Если Need недоступен, используется доступный Greed. В режимах Need и Greed плагин автоматически выбирает Pass, если игра разрешает только его или в сумке уже есть такой же уникальный предмет, например Coffer. При заполненной сумке и доступном Need или Greed решение остаётся за игроком. В режимах Need и Greed можно запустить один заход, даже если маунт уже есть у всех. Отправленные броски нельзя отменить.
- После раздачи выход выполняется при исчезновении сундука или выходе остальных игроков. Активные позиции лута и неоткрытые сундуки блокируют выход. Кнопка ручного подтверждения не обходит эти проверки.
- Ручной выход сохраняет активность и прогресс. При прежнем составе и лидере цикл продолжится автоматически. При неизвестном получателе проверьте отметки, затем нажмите «Продолжить» или введите /mountloop resume. При изменении состава нужно вернуть прежнюю группу либо остановить фарм и начать заново.
- В случае ошибки или тайм-аута проверьте сообщение в окне. Пауза сохраняет уже отправленные броски. Для восстановления застрявшей очереди сначала дождитесь её завершения.
- /mountloop stop отключает цикл и запущенные им боевые режимы на текущем клиенте. Закрытие окна оставляет цикл активным. Уже отправленную заявку команда не отзывает, из текущего боя не выходит. При ошибке IPC проверьте RSR и /bmrai off, журнал доступен через /xllog.

## Сборка

Требуются .NET SDK 10 и библиотеки Dalamud API 15 в стандартной папке XIVLauncher либо DALAMUD_HOME. Из корня распакованного архива выполните

    dotnet build Source/MountLoop -c Release
    dotnet run --project Source/Tests

## Список испытаний

Испытание | Предмет | Маунт
--- | --- | ---
the Bowl of Embers (Extreme) | Aithon Whistle | Aithon
the Navel (Extreme) | Gullfaxi Whistle | Gullfaxi
the Howling Eye (Extreme) | Xanthos Whistle | Xanthos
the Whorleater (Extreme) | Enbarr Whistle | Enbarr
the Striking Tree (Extreme) | Markab Whistle | Markab
the Akh Afah Amphitheatre (Extreme) | Boreas Whistle | Boreas
Thok ast Thok (Extreme) | Rose Lanner Whistle | rose lanner
the Limitless Blue (Extreme) | White Lanner Whistle | white lanner
the Minstrel's Ballad: Thordan's Reign | Round Lanner Whistle | round lanner
Containment Bay S1T7 (Extreme) | Warring Lanner Whistle | warring lanner
the Minstrel's Ballad: Nidhogg's Rage | Dark Lanner Whistle | dark lanner
Containment Bay P1T6 (Extreme) | Sophic Lanner Whistle | Sophic lanner
Containment Bay Z1T9 (Extreme) | Demonic Lanner Whistle | Demonic lanner
the Pool of Tribute (Extreme) | Reveling Kamuy Fife | reveling kamuy
Emanation (Extreme) | Blissful Kamuy Fife | blissful kamuy
the Minstrel's Ballad: Shinryu's Domain | Legendary Kamuy Fife | legendary kamuy
the Jade Stoa (Extreme) | Auspicious Kamuy Fife | auspicious kamuy
the Great Hunt (Extreme) | Rathalos Whistle | Rathalos
the Minstrel's Ballad: Tsukuyomi's Pain | Lunar Kamuy Fife | lunar kamuy
Hells' Kier (Extreme) | Euphonious Kamuy Fife | euphonious kamuy
the Wreath of Snakes (Extreme) | Hallowed Kamuy Fife | hallowed kamuy
the Dancing Plague (Extreme) | Fae Gwiber Trumpet | fae gwiber
the Crown of the Immaculate (Extreme) | Innocent Gwiber Trumpet | innocent gwiber
the Minstrel's Ballad: Hades's Elegy | Shadow Gwiber Trumpet | shadow gwiber
Cinder Drift (Extreme) | Ruby Gwiber Trumpet | ruby gwiber
the Seat of Sacrifice (Extreme) | Gwiber of Light Trumpet | gwiber of light
Castrum Marinum (Extreme) | Emerald Gwiber Trumpet | emerald gwiber
the Cloud Deck (Extreme) | Diamond Gwiber Trumpet | diamond gwiber
the Minstrel's Ballad: Hydaelyn's Call | Lynx of Divine Light Flute | lynx of divine light
the Minstrel's Ballad: Zodiark's Fall | Lynx of Eternal Darkness Flute | lynx of eternal darkness
the Minstrel's Ballad: Endsinger's Aria | Bluefeather Lynx Flute | bluefeather lynx
Storm's Crown (Extreme) | Lynx of Imperious Wind Flute | lynx of imperious wind
Mount Ordeals (Extreme) | Lynx of Righteous Fire Flute | lynx of righteous fire
the Voidcast Dais (Extreme) | Lynx of Fallen Shadow Flute | lynx of fallen shadow
the Abyssal Fracture (Extreme) | Lynx of Abyssal Grief Flute | lynx of abyssal grief
