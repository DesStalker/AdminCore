# AdminCore QA на Windows

## Стан перед перезавантаженням хоста, 29 листопада 2026

На ПК оператора встановлено Windows 11 Pro 24H2 x64, збірка 26100.8457. Intel Core i7-11800H має 8 ядер і 16 логічних процесорів. Із 32 ГіБ RAM під час діагностики було доступно 10,63 ГіБ. На C: було вільно 502,93 ГіБ, на D: — 198,45 ГіБ. Адміністративні повноваження підтверджено. Гіпервізор Windows уже працював. WSL 2.7.14 зареєстрував Ubuntu у стані Stopped із версією WSL 2.

За погодженням увімкнено компоненти Hyper-V через DISM з `-NoRestart`. Windows повернула `RestartNeeded=True`. До перезапуску служба керування VM та команда Get-VM були недоступні. Перша дія після перезапуску — повторно перевірити службу, список VM, мережевий комутатор і WSL. Гостьову ОС ще не встановлено. Контрольна точка, журнали нативного тесту та скриншоти з’являться після першого фактичного прогону.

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

Виконано перший запуск із порожнім VHDX. Через Hyper-V отримано кадр UEFI 1024×768 з повідомленням про відсутність завантажувача ОС. VMConnect не відкривався. Після перевірки прошивку вимкнено, Hyper-V підтвердив `Off` і 0 байтів виділеної RAM. Локальні докази — `artifacts/windows-qa/firmware-post-reboot.png` та `artifacts/windows-qa/firmware-run.json`. Стан підготовки — `awaiting-media`. Перевірка AdminCore Desktop, PowerShell Direct і створення контрольної точки очікують встановлення гостьової Windows.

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

4. Поверніться до PowerShell хоста. За бажання збережіть виділені гостьові облікові дані через Windows DPAPI під своїм обліковим записом у приватному каталозі VM. У новому вікні PowerShell повторіть команди визначення `$private` та `$id` з кроку 1.

```powershell
$guestCred = Get-Credential -UserName 'AC-QA-W11\qa-runner' -Message 'Guest QA account'
$guestCred | Export-Clixml -LiteralPath "$private\qa-runner.credential.xml"
.\qa\windows\Initialize-QAGuest.ps1 -GuestCredential $guestCred
Stop-VM -VM (Get-VM -Id $id)
```

Ініціалізація перевіряє ідентичність гостя та його розблокований сеанс, від’єднує DVD та створює першу стандартну контрольну точку **QA Ready** із пам’яттю гостьової ОС. Відновлення повертає VM до цього сеансу й відкидає подальші зміни тестового диска. Облікові дані гостя й контрольна точка зберігаються лише на хості з обмеженим доступом. [Контрольні точки Hyper-V](https://learn.microsoft.com/en-us/windows-server/virtualization/hyper-v/checkpoints).

## Звичайний прогін

```powershell
$guestCred = Import-Clixml -LiteralPath "$env:ProgramData\AdminCore-QA\qa-runner.credential.xml"
.\qa\windows\Invoke-DesktopQA.ps1 -RestoreReady -GuestCredential $guestCred -DesktopDist '.\artifacts\windows-qa\desktop-2.1.4-win-x64'
```

Початковий стан VM — Off. Контролер звіряє GUID, відновлює QA Ready, готує архів із дозволених файлів збірки, перевіряє SHA-256 після передачі й запускає одноразове завдання в інтерактивному сеансі гостя. Курсор і вікна належать цьому сеансу. Гостьовий сценарій відхиляє запуск на фізичному ПК ще до завантаження бібліотек GUI.

Перевірка відкриває справжній AdminCore Desktop з адресою loopback і приватним профілем. Вона вводить тестовий логін, натискає кнопку входу з порожнім паролем, читає повідомлення валідації та перемикає тему. Для перевірки зміни розміру вікна, прокручування й курсора тест також створює окреме контрольне вікно всередині гостя. Результати для нього й для AdminCore розрізняються у журналі. Перевірка сповіщень фіксує доступність WinRT і служб WPN. Доставлення конкретного сповіщення та вхід на сервер потребують окремих сценаріїв.

Результати записуються на хості до `artifacts/qa/windows/<runId>/`. Успішний прогін має містити:

- `login-light.png` та `login-dark.png` — знімки вікна застосунку.
- `smoke.log` і `result.json` — події та перевірки всередині гостя.
- `host-summary.json` — ідентифікатори, контрольні суми, код повернення, `status=passed` та `finalVmState=Off`.

Після помилки контролер намагається отримати доступні журнали й штатно вимкнути VM. Якщо вимкнення не підтверджено, перегляньте `host-summary.json` і фактичний стан саме цієї машини через `Get-VM -Id $id`.

## Вибір рівня перевірки

| Що перевіряємо | Де запускати |
| --- | --- |
| Серверні правила, API та дозволи | Інтеграційні сценарії, зокрема `tests/api-smoke.ps1`, проти окремої тестової інсталяції |
| Web Client | Playwright Headless, наприклад `tests/web-smoke.py`, із тестовими даними |
| Логіка та компонування компонентів Desktop | Avalonia Headless, коли перевірка не потребує нативної поверхні Windows |
| Реальне вікно, Windows UI Automation, системний курсор гостя, знімок вікна | AdminCore QA |
