# MountLoop 0.1.1 · Dalamud API 15

Экспериментальная сборка. Проверена компиляция с локальными библиотеками и логика учёта. Полный цикл на сервере не тестировался. Автоматизация нарушает правила FFXIV и может привести к блокировке.

## Установка через Dalamud

Откройте /xlsettings → Experimental → Custom Plugin Repositories. Добавьте ссылку кнопкой + и сохраните настройки.

```text
https://raw.githubusercontent.com/EvgenA12/MountLoop/main/pluginmaster.json
```

В /xlplugins найдите MountLoop и нажмите Install. Нужны Boss Mod Reborn и Rotation Solver Reborn. Если уже загружена локальная версия MountLoop, отключите её перед установкой из репозитория.

## Ручная установка из latest.zip

1. Распакуйте архив в постоянную папку. Оставьте MountLoop.dll и MountLoop.json рядом.
2. В настройках Dalamud откройте Experimental → Dev Plugin Locations. Добавьте полный путь к MountLoop.dll и сохраните настройки.
3. Откройте /xlplugins → Dev Tools → Installed Dev Plugins и включите MountLoop.
4. Загрузите Boss Mod Reborn и Rotation Solver Reborn. Обычный BossMod отключите из-за совпадающих каналов IPC. Локальные версии при разработке — BMR 7.5.8.15 и RSR 7.5.8.18. После обновления клиента проверьте совместимость. Для подхода к сундуку лидеру дополнительно нужен vnavmesh.

## Первый запуск

- Проверьте настройки движения BMR и наличие ротации RSR для своего класса. Отключите AI и RSR Auto перед стартом. Выключите другие средства автоматической очереди, принятия приглашений и выхода. Оставьте обычные правила лута, без Minimum IL и Silence Echo.
- Сформируйте обычную группу. Для автопринятия и боя каждый участник устанавливает и запускает плагин у себя. Лидер не управляет чужими клиентами.
- Откройте /mountloop. На всех клиентах выберите один бой и одинаково отметьте участников, у которых маунт уже есть. У каждого клиента свой список. Ваш собственный маунт или предмет в сумке проверяется при старте. Если играете соло, достаточно одного клиента.
- Сначала запускают участники, последним лидер. Через 8 секунд лидер отправляет заявку с Unrestricted Party и без Level Sync. Перед подтверждением плагин сверяет ID задания и параметры. При отказе или ошибке очереди проверьте статус и перезапустите вручную.
- В задании плагин запрашивает состояние модуля и пресета через BossMod IPC, управляет AI командой /bmrai и включает Auto через RotationSolverReborn.ChangeOperatingMode. Если бой не начинается сам, выберите цель и начните бой. Прохождение механик зависит от класса, группы, настроек и поддержки боя в BMR.
- После победы лидер пытается открыть доступный сундук рядом. При включённой опции vnavmesh он может подойти к нему. Если навигация недоступна, подойдите сами. В The Great Hunt могут требоваться отдельные взаимодействия.
- Авто-Need включён по умолчанию для маунта выбранного испытания после победы. Если маунт уже отмечен, есть в коллекции или лежит в сумке, броска не будет. При недоступном Need, заполненном инвентаре или отсутствии подтверждения проверьте раздачу вручную. Остальные предметы и Pass остаются ручными. Переключатель доступен в /mountloop. Получение предмета засчитывается до его использования. Личные отметки сохраняются по ID персонажа и предмета. Добыча за тотемы, случайный Nightmare и обмен у торговца не учитываются автоматически для других игроков.
- Если получатель неизвестен или сундук не обнаружен, проверьте журнал, исправьте отметки и нажмите «Сундуки проверены, лут разобран». При активной раздаче плагин ждёт. Когда все отмечены, после выхода новая заявка не отправляется. Клиент с несовпадающими отметками можно остановить вручную.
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


