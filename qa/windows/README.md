# AdminCore QA на Windows

## Готовий стенд на ПК оператора

29 листопада 2026 року в Hyper-V встановлено й активовано Windows 11 Enterprise Evaluation 26H2 x64, збірка `26300.9974`. Гостьова служба ліцензування після оновлення показала строк дії до **27 лютого 2027 року** за київським часом. Для подальшої експлуатації після цієї дати потрібна чинна ліцензія. [Дані гостьової Windows](../../artifacts/windows-qa/setup-26h2/guest-ready-os.json).

Чиста контрольна точка `QA Ready`, GUID `7dc5636d-6bdb-4737-a0e6-5334101a434e`, містить розблокований локальний сеанс `AC-QA-W11\qa-runner`. Перед створенням перевірено ідентичність VM, сеанс базової консолі Hyper-V та відповідь Explorer. Інсталяційний DVD від’єднано. Після тесту контролер штатно вимикає VM. Для повторення скористайтеся командою в розділі [Звичайний прогін](#звичайний-прогін).

### Практична перевірка

У прогоні `7f88e224-06cc-4f5b-a52f-bf7a9fe65205` VM відновилася з контрольної точки. Контролер через PowerShell Direct передав збірку Desktop `2.1.4.0`, звірив контрольну суму в гості та запустив одноразове завдання з інтерактивним токеном у сеансі 2. Сценарій керував нативним вікном через Windows UI Automation. Повний цикл, включно зі збереженням доказів та вимкненням VM, тривав 103 секунди. [Хостовий звіт](../../artifacts/qa/windows/7f88e224-06cc-4f5b-a52f-bf7a9fe65205/host-summary.json) · [Гостьовий журнал](../../artifacts/qa/windows/7f88e224-06cc-4f5b-a52f-bf7a9fe65205/smoke.log).

| Де | Що підтверджено |
| --- | --- |
| Вікно AdminCore Desktop | Введення локальної адреси й синтетичного логіна, натискання «Увійти», повідомлення «Введіть логін і пароль.», перемикання теми та закриття вікна. [Світла тема](../../artifacts/qa/windows/7f88e224-06cc-4f5b-a52f-bf7a9fe65205/login-light.png) · [Темна тема](../../artifacts/qa/windows/7f88e224-06cc-4f5b-a52f-bf7a9fe65205/login-dark.png) |
| Контрольне вікно WinForms у гості | Розмір змінився з 376×199 до 436×249, перший видимий елемент списку — з 0 до 14. Гостьовий курсор перемістився з `(512,384)` у `(544,398)` і повернувся у вихідну позицію. Форма входу AdminCore має фіксований розмір і в цьому сеансі вмістилася без прокручування. |
| Оболонка Windows | Отримано подію `BalloonTipShown` для тимчасового значка QA. API WinRT доступне, служби сповіщень працювали. Тест не викликає прикладний WinRT toast від AdminCore. |

Другий послідовний прогін із тієї самої контрольної точки тривав 116 секунд і також завершився `passed`, кодом `0` і станом `Off`. Після вимкнення Hyper-V показав 0 байтів RAM, виділених VM. [Звіт повторного прогону](../../artifacts/qa/windows/db9d72c9-9171-40a5-beed-717715a8c870/host-summary.json).

Сценарій використовує loopback і синтетичний логін. Автентифікація до серверної інсталяції потребує окремого тестового сервера та облікового запису. Під час налагодження виявлено залежність допоміжної перевірки курсора від клавіатурного фокуса та замалий час очікування першого вікна. У перевіреному сценарії координата звіряється з видимим вікном гостя, а холодний старт може тривати до 90 секунд. Знімки та журнали зберігаються локально у проігнорованому Git каталозі `artifacts`.

## Стан перед перезавантаженням хоста, 29 листопада 2026

На ПК оператора встановлено Windows 11 Pro 24H2 x64, збірка 26100.8457. Intel Core i7-11800H має 8 ядер і 16 логічних процесорів. Із 32 ГіБ RAM під час діагностики було доступно 10,63 ГіБ. На C: було вільно 502,93 ГіБ, на D: — 198,45 ГіБ. Адміністративні повноваження підтверджено. Гіпервізор Windows уже працював. WSL 2.7.14 зареєстрував Ubuntu у стані Stopped із версією WSL 2.

За погодженням увімкнено компоненти Hyper-V через DISM з `-NoRestart`. Windows повернула `RestartNeeded=True`. До перезапуску служба керування VM та команда Get-VM були недоступні. Результати перевірки служб, списку VM та комутаторів після перезапуску наведено нижче.

Архів Desktop із випуску `v2.1.0-rc.3.2`, коміт `104758307cc770c523913ab78689756efafbc26e`, звірено з контрольною сумою GitHub. Версія EXE — `2.1.4.0`.

| Підготовлений матеріал | Розташування від кореня репозиторію |
| --- | --- |
| Інвентаризація хоста | `artifacts/windows-qa/host.json` |
| Збірка для передачі | `artifacts/windows-qa/desktop-2.1.4-win-x64/` |
| Версія та SHA-256 архіву й EXE | `artifacts/windows-qa/desktop-staging.json` |

SHA-256 релізного ZIP — `a873c8824713c6ee12197037590030ff3c7b01631ac077d2fa5c6ed643e82332`. Якщо локального каталогу збірки немає, можна розпакувати перевірений ZIP `AdminCore-Desktop-2.1.0-rc.3.2-win-x64.zip` і передати його каталог через `-DesktopDist`. [Випуск AdminCore](https://github.com/DesStalker/AdminCore/releases/tag/v2.1.0-rc.3.2).

До перезапуску перевірено синтаксис усіх шести сценаріїв у Windows PowerShell 5.1 і PowerShell 7.6.9, пакування 220 файлів застосунку та одного тестового сценарію, а також SHA-256 упакованого EXE. Окремо виконана перевірка ідентичності гостя відхилила фізичний ПК до будь-яких дій із GUI.

## Стан після перезапуску, 29 листопада 2026

Служби `vmms`, `vmcompute` і `hns` запустилися. До створення стенда Hyper-V повернув порожній список VM. Окремо доступні Default Switch та внутрішній комутатор WSL, Ubuntu зареєстрована як WSL 2. Підготовлено **AdminCore QA**, GUID `3cbc2573-e37e-402c-85d8-8ed7cf5f27ea`. Інвентаризація збережена у `artifacts/windows-qa/host-post-reboot.json`.

Виконано перший запуск із порожнім VHDX. Через Hyper-V отримано кадр UEFI 1024×768 з повідомленням про відсутність завантажувача ОС. VMConnect не відкривався. Після перевірки прошивку вимкнено, Hyper-V підтвердив `Off` і 0 байтів виділеної RAM. Локальні докази — `artifacts/windows-qa/firmware-post-reboot.png` та `artifacts/windows-qa/firmware-run.json`. На момент перевірки прошивки реєстрація мала стан `awaiting-media`.

Після реєстрації Microsoft завантажено англомовний ISO Windows 11 Enterprise Evaluation 26H2 x64 (8 225 329 152 байти). Перевірено SHA-256 оригіналу та копії, підключеної тільки до цієї VM. Гостьова Windows Setup розпочала встановлення на єдиний порожній диск. Локальні кадри інсталятора та дані носія — у `artifacts/windows-qa/setup-26h2/`. Для ручного перегляду гостьової консолі за потреби підготовлено `artifacts/windows-qa/AdminCore QA Console.lnk`.

## Налаштування на новому хості та продовження на цьому ПК

Команди хоста нижче виконуються з кореня репозиторію у 64-бітному **Windows PowerShell 5.1** із правами адміністратора.

```powershell
.\qa\windows\Get-QAHost.ps1 | ConvertTo-Json -Depth 6
Get-Service vmms
Get-VM | Select-Object Name, Id, State
Get-VMSwitch | Select-Object Name, Id, SwitchType
```

1. На новому хості створіть обладнання командою `.\qa\windows\New-QAVM.ps1`. На ПК оператора VM вже є. Для встановлення потрібен офіційний Windows 11 x64 ISO із правом використання у VM. Для 90-денної Enterprise Evaluation Microsoft передбачає реєстрацію. Після неї перша команда нижче завантажує en-US x64 ISO й перевіряє розмір та SHA-256. Для власного ліцензованого образу задайте `$iso` як локальний шлях і передайте опублікований для нього `-ExpectedSha256` сценарію підключення носія. [Реєстрація Microsoft](https://info.microsoft.com/ww-landing-windows-11-enterprise.html) · [Microsoft Evaluation Center](https://www.microsoft.com/en-us/evalcenter/download-windows-11-enterprise) · [Контрольні суми Microsoft](https://support.microsoft.com/en-us/servicing/os/windows/docs/2026/09/verify-the-authenticity-of-a-windows-11-enterprise-evaluation-iso-file).

```powershell
$iso = .\qa\windows\Get-QAEvaluationMedia.ps1
.\qa\windows\Set-QAInstallationMedia.ps1 -IsoPath $iso
$private = Join-Path $env:ProgramData 'AdminCore-QA'
$id = [guid](Get-Content -LiteralPath "$private\qa-vm.json" -Raw | ConvertFrom-Json).vmId
Start-VM -VM (Get-VM -Id $id)
```

2. Підтверджена конфігурація — Generation 2, 2 vCPU, динамічна RAM 4–6 ГіБ, динамічний VHDX 80 ГіБ, Secure Boot з шаблоном MicrosoftWindows і vTPM. Мережевий адаптер підключений до Windows Default Switch. Гостьові команди й передача файлів використовують PowerShell Direct за GUID VM після встановлення Windows. Обладнання, стан та приватна копія інсталяційного носія зберігаються у `%ProgramData%\AdminCore-QA`. Під час встановлення `.\qa\windows\Get-QAConsoleImage.ps1` читає кадр з екрана зареєстрованої VM та повертає шлях до PNG. VMConnect для цього не потрібний.

3. Одноразово завершіть Windows Setup у гостьовій консолі, включно з ліцензійними умовами й активацією. Для Evaluation запишіть дату завершення, показану `slmgr /xpr`, також на хості. Контрольні точки призначені для відновлення тестових даних у межах дійсної ліцензії. Задайте гостю ім’я `AC-QA-W11`. Створіть у ньому окремого локального адміністратора `qa-runner` із власним паролем. Ці права потрібні для керування через PowerShell Direct, а графічний тест використовує обмежений токен. Увійдіть цим користувачем у базовій консолі Hyper-V, дочекайтеся робочого столу Explorer і залиште його розблокованим на час створення контрольної точки. Це початкове налаштування можливе в узгоджений з оператором час. Штатні тестові прогони працюють із закритим VMConnect. [PowerShell Direct](https://learn.microsoft.com/en-us/windows-server/virtualization/hyper-v/powershell-direct).

   Поки завантажувальний DVD підключений, можна керувати звичайними екранами інсталятора через `.\qa\windows\Send-QASetupKey.ps1 -Key Tab` або `-Key Enter` і перевіряти результат через `Get-QAConsoleImage.ps1`. Команда звертається до клавіатури саме цієї VM. Власник QA-акаунта вводить свої облікові дані безпосередньо в гостьовому сеансі.

4. На перевіреному образі майстер запропонував створення локального користувача через **Sign-in options → Domain join instead → Who’s going to use this device?** Цим шляхом створено виділений акаунт `qa-runner`. PowerShell Direct підтвердив, що VM працює поза доменом. Пароль та окремі випадкові відповіді для відновлення зберігаються через Windows DPAPI в приватному каталозі хоста. На цьому ПК використовуйте вже створений файл через `Import-Clixml`. Для нової інсталяції з паролем, заданим вручну, скористайтеся двома першими командами нижче. Для обох варіантів перед `Initialize-QAGuest` потрібен розблокований сеанс `qa-runner` у базовій консолі. У новому вікні PowerShell повторіть визначення `$private` та `$id` з кроку 1.

```powershell
$guestCred = Get-Credential -UserName 'AC-QA-W11\qa-runner' -Message 'Guest QA account'
$guestCred | Export-Clixml -LiteralPath "$private\qa-runner.credential.xml" -NoClobber
.\qa\windows\Initialize-QAGuest.ps1 -GuestCredential $guestCred
Stop-VM -VM (Get-VM -Id $id)
```

Ініціалізація перевіряє ідентичність гостя та його розблокований сеанс, від’єднує DVD та створює першу стандартну контрольну точку **QA Ready** із пам’яттю гостьової ОС. Відновлення повертає VM до цього сеансу й відкидає подальші зміни тестового диска. Облікові дані гостя й контрольна точка зберігаються лише на хості з обмеженим доступом. [Контрольні точки Hyper-V](https://learn.microsoft.com/en-us/windows-server/virtualization/hyper-v/checkpoints).

## Звичайний прогін

```powershell
.\qa\windows\Invoke-DesktopQA.ps1 -RestoreReady -DesktopDist '.\artifacts\windows-qa\desktop-2.1.4-win-x64'
```

Початковий стан VM — Off. Контролер читає гостьовий пароль через DPAPI з приватного каталогу реєстрації VM під тим самим обліковим записом Windows, який його зберіг. Він звіряє GUID, відновлює QA Ready, готує архів із дозволених файлів збірки, перевіряє SHA-256 після передачі й запускає одноразове завдання в інтерактивному сеансі гостя. Курсор і вікна належать цьому сеансу. Гостьовий сценарій відхиляє запуск на фізичному ПК ще до завантаження бібліотек GUI.

Перевірка відкриває справжній AdminCore Desktop з адресою loopback і приватним профілем. Вона вводить тестовий логін, натискає кнопку входу з порожнім паролем, читає повідомлення валідації та перемикає тему. Для перевірки зміни розміру вікна, прокручування й курсора тест також створює окреме контрольне вікно всередині гостя. Результати для нього й для AdminCore розрізняються у журналі. Перевірка сповіщень фіксує доступність WinRT та служб WPN і до шести секунд очікує на подію `BalloonTipShown` від тестового значка в області сповіщень Windows. Доставлення WinRT toast від самого AdminCore та вхід на сервер потребують окремих сценаріїв.

Результати записуються на хості до `artifacts/qa/windows/<runId>/`. Успішний прогін має містити:

- `login-light.png` та `login-dark.png` — знімки вікна застосунку.
- `smoke.log` і `result.json` — події та перевірки всередині гостя.
- `host-summary.json` — ідентифікатори, контрольні суми, код повернення, `status=passed` та `finalVmState=Off`.

Після помилки контролер намагається отримати доступні журнали й штатно вимкнути VM. Якщо вимкнення не підтверджено, перегляньте `host-summary.json` і фактичний стан саме цієї машини через `Get-VM -Id $id`.

## Перевірка адміністративних редакторів

Для перевірки RC.3.4 підготуйте окремий AdminCore Server з власними тестовими базами PostgreSQL, ролями та каталогом модулів. У перевіреній конфігурації встановлено пакети Notes, Task Manager і Printer Monitoring. Створіть у цій інсталяції окремого адміністратора з логіном `qa-…`. Збережіть його `PSCredential` через `Export-Clixml` у приватному каталозі стенда під тим обліковим записом Windows, який запускатиме тест. Гостьовий обліковий запис `qa-runner` має власний окремий пароль.

Запустіть тестовий сервер із двома адресами Kestrel на порту 51833. Loopback хоста обслуговує Playwright та API-перевірки, адреса хостового інтерфейсу Default Switch обслуговує VM. Її потрібно визначати заново після зміни мережі. У процесі запуску тестового сервера задайте `ASPNETCORE_URLS` як `"http://127.0.0.1:51833;http://${qaGateway}:51833"` після обчислення `$qaGateway` нижче. Для вхідного TCP-з’єднання дозвольте лише інтерфейс `$qaInterface`, локальну адресу `$qaGateway`, локальний порт 51833 та поточну підмережу Default Switch. Видаліть це тимчасове правило після закінчення серії тестів.

З кореня репозиторію у Windows PowerShell 5.1 із правами адміністратора:

```powershell
$qaAdmin = Import-Clixml -LiteralPath "$env:ProgramData\AdminCore-QA\rc33-api.credential.xml"
$qaSwitch = Get-VMSwitch -Id c08cb7b8-9b3c-408e-8e30-5e16a3aeb444
$qaInterface = "vEthernet ($($qaSwitch.Name))"
$qaGateway = (Get-NetIPAddress -InterfaceAlias $qaInterface -AddressFamily IPv4 -AddressState Preferred | Select-Object -First 1).IPAddress
.\qa\windows\Invoke-DesktopQA.ps1 -RestoreReady -DesktopDist '.\artifacts\rc3.4\desktop-win-x64' -TestServer "http://${qaGateway}:51833" -TestAdmin $qaAdmin -TestRestriction -TestTimeoutSeconds 600 -OutputDirectory '.\artifacts\rc3.4\native'
```

Параметри `-TestServer` і `-TestAdmin` вмикають сценарій `adminEditors`. Додатковий параметр `-TestRestriction` короткочасно вмикає обмеження звичайного доступу у тестовій інсталяції й відновлює початковий стан після перевірки. Резервуйте цей проміжок для одного тесту. Секрет передається у VM через PowerShell Direct та зберігається через гостьовий DPAPI на час прогону. Desktop входить до тестового API через гостьовий loopback із пересиланням на хост і відкриває профіль автентифікованого адміністратора. Сценарій працює з окремими тестовими записами користувача та групи. У каталозі прогону зберігаються скриншоти `editor-*.png`, `smoke.log`, `result.json` та `host-summary.json`. Сценарій порівнює координати перемикачів та підписів до і після змін, вимірює жовту заливку й рамку на кадрах обох тем та перевіряє неперервність стику активної вкладки з панеллю. Підказку на сфокусованому дозволі відкриває клавіша F1 у гостьовому сеансі. Кадр зі спливною підказкою зберігається в `editor-keyboard-hint.png`. Без параметрів автентифікованого тесту запускається базовий сценарій форми входу `adminCoreLogin`.

## Перевірка непрочитаних сповіщень RC.4.1

Для перевірки компактної панелі використайте ізольовану інсталяцію з Tasks 1.4.1, Notifications 1.0.1 і ручним призначенням. Запустіть у Windows PowerShell 5.1 від адміністратора з обліковими даними **тестового** адміністратора. Змінна `$qaGateway` містить адресу хоста з боку Default Switch.

```powershell
.\qa\windows\Invoke-DesktopQA.ps1 -RestoreReady -DesktopDist '.\artifacts\rc4.1\desktop-win-x64' -TestServer "http://${qaGateway}:51835" -TestAdmin $qaAdmin -TestUnreadPopover -TestTimeoutSeconds 500 -OutputDirectory '.\artifacts\rc4.1\native'
```

Сценарій створює тимчасового працівника з правами обробки заявок. Після створення заявки адміністратором він звіряє її номер та UUID повідомлення з тегом нативного Windows toast у гостьовій ОС. Виконуються дії через UI Automation та клавіатурою у гостьовому сеансі, перевірка довгого списку, двох тем, історії й серверного стану прочитання. Після завершення тестовий обліковий запис деактивується. Код завершення сценарію та кінцевий стан VM зберігаються у `host-summary.json`.

Для перевірки затриманого підтвердження й відмови запису в самій нативній панелі достатньо `dotnet run --project tests/DesktopReadback -c Release -- unread-write`. Сценарій Avalonia Headless керує відповідями тестового клієнта модуля.

## Перевірка сповіщень RC.4

Встановіть у тестовій інсталяції пакети Tasks, Notifications і ShellFixture. Використайте той самий тестовий сервер та обліковий запис адміністратора.

```powershell
.\qa\windows\Invoke-DesktopQA.ps1 -RestoreReady -DesktopDist '.\artifacts\rc4\desktop-win-x64' -TestServer "http://${qaGateway}:51833" -TestAdmin $qaAdmin -TestExtensions -TestTimeoutSeconds 600 -OutputDirectory '.\artifacts\rc4\native'
```

Сценарій створює тимчасового користувача, надає й відкликає його доступ до двох розширень та відкриває кожне у запущеному Desktop. Користувач створює заявку, адміністратор бере її в роботу. Під час доставки Desktop згорнутий. Тест звіряє ідентифікатор отриманого повідомлення і його заголовок із записом в історії WinRT на гостьовій Windows. Потім операторські дії через UI Automation перевіряють читання, відкриття заявки та налаштування. Тестовий обліковий запис деактивується після прогону. Кадри гостьового екрана зберігаються під іменами `extensions-*.png`, а ідентифікатори реальної доставки — у `result.json`.

## Вибір рівня перевірки

| Що перевіряємо | Де запускати |
| --- | --- |
| Серверні правила, API та дозволи | Інтеграційні сценарії, зокрема `tests/api-smoke.ps1`, проти окремої тестової інсталяції |
| Web Client | Playwright Headless, наприклад `tests/web-smoke.py`, із тестовими даними |
| Логіка та компонування компонентів Desktop | Avalonia Headless, коли перевірка не потребує нативної поверхні Windows |
| Реальне вікно, Windows UI Automation, системний курсор гостя, знімок вікна | AdminCore QA |

## Перевірка постачання Windows 2.1.0

`Invoke-InstallerQA.ps1` запускає реальний Inno Setup у розблокованому сеансі `qa-runner` з обмеженим токеном та фіксує реєстрацію HKCU, обидва типи ярликів, запуск установленого EXE, оновлення й штатне видалення. Для повторення сценарію оновлення підготуйте тестовий інсталятор 2.0.99 із прийнятим portable RC.4.1 і тим самим AppId. Цей файл є тестовою передумовою й до випуску не входить. У PowerShell 7

```powershell
./deployment/windows/Build-Setup.ps1 -DesktopDist artifacts/rc4.1/desktop-win-x64 -Version 2.0.99 -OutputDirectory artifacts/final/qa/previous
```

Для наскрізної перевірки потрібні окрема інсталяція Compose з установленим Task Manager, API на loopback хоста та синтетичний адміністратор `qa-…`. Команда нижче виконується у Windows PowerShell 5.1 на хості. Обидва мережеві параметри можна опустити для перевірки інсталятора без сервера.

```powershell
$qa = Import-Clixml "$env:ProgramData/AdminCore-QA/rc33-api.credential.xml"
./qa/windows/Invoke-InstallerQA.ps1 -DesktopDist artifacts/final/desktop-win-x64 -SetupFile artifacts/final/AdminCore-Desktop-2.1.0-win-x64-Setup.exe -PreviousSetupFile artifacts/final/qa/previous/AdminCore-Desktop-2.0.99-win-x64-Setup.exe -LocalApiPort 51836 -TestAdmin $qa
```

На час перевірки зі справжнім сервером контролер піднімає тимчасовий TCP relay і правило брандмауера лише на внутрішньому Hyper-V Default Switch. Гостьовий клієнт звертається до свого loopback. Після завершення контролер закриває relay, прибирає правило та штатно вимикає VM.
