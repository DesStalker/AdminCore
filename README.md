# AdminCore

AdminCore об’єднує моніторинг принтерів, заявки й адміністрування в одному робочому просторі. У стабільному випуску **2.1.1** сервер і Web постачають автономний Desktop **2.1.0**. Браузер і нативний Windows-клієнт завантажують окремі компоненти встановлених модулів. Для обох клієнтів діють ті самі серверні права та правила обробки даних.

[Фінальний випуск і SHA-256](https://github.com/DesStalker/AdminCore/releases/tag/v2.1.1) · [Технічний опис і докази](docs/prototype-2.1.md) · [Приймання функціональності RC.4.1](docs/rc4-1.md) · [Контракт модулів](docs/module-contract.md) · [Відновлення](docs/restore.md) · [Прийняті етапи 2–4](docs/stages-2-4.md)

## Встановлення версії 2.1.1

- **Новий Linux x64 сервер.** Завантажте Docker-комплект із приватного випуску. Він містить серверний образ для `docker load`, конфігурацію Compose, чотири робочі модулі та інсталятор клієнта. На хості з systemd увімкніть автозапуск Docker Engine командою `sudo systemctl enable --now docker`. Політика Compose `unless-stopped` запускає служби після перезапуску Docker. Для самостійного домену використовуйте Caddy із комплекту, для наявного проксі — конфігурацію з loopback. [Перший запуск, адміністратор, резервування й відновлення](deployment/docker/README.md)
- **Windows x64.** Увійдіть у Web, відкрийте **Мій простір** і натисніть **Завантажити Desktop**. Картка показує версію Windows-клієнта та SHA-256. Відкрийте завантажений інсталятор і за потреби виберіть ярлик на робочому столі. Клієнт встановлюється для поточного користувача. Інсталятор поширюється без цифрового підпису видавця. У приватному випуску також доступний portable ZIP. [Увійти в AdminCore](https://130.61.220.57/)
- **Нативний Linux.** Серверний tar.gz та окремий комплект розгортання підходять для наявної інсталяції systemd/PostgreSQL. Саме цей варіант працює на OCI. [Інструкція](#сервер-ubuntu)

## Запуск на операторському ПК

1. Двічі клацніть **AdminCore Printer Simulator** на робочому столі. Вікно запускає передавання даних чотирьох віртуальних пристроїв. Залиште його відкритим на час демонстрації.
2. Відкрийте [Web Client](https://130.61.220.57/) або ярлик **AdminCore Desktop**. Адреса робочого сервера — `https://130.61.220.57`. Логін і пароль для відповідної ролі лежать у локальному файлі `credentials.txt` у корені проєкту. Обліковий запис `demo` призначено для користувацьких дій, `operator` — для обробки заявок і адміністрування.
3. У Web під `demo` виберіть **Printer Monitoring → Кольоровий МФП → Повідомити про проблему**. Якщо щодо нього вже відкрита заявка, команда має назву **Повідомити про іншу проблему**. Форма заявки вже містить цей принтер. Для принтера у простої картка показує відому причину та очікуване повернення. Додайте опис і пріоритет, підтвердьте створення. Щоб оглянути завершений приклад без створення нової заявки, відкрийте **Task Manager → №2**.
4. У Desktop під `operator` відкрийте ту саму заявку. Призначте відповідального, змініть статус або пріоритет і додайте коментар. Перейдіть до Web, оновіть картку та звірте історію.
5. У вікні симулятора виберіть пристрій, сценарій, рівень тонера й лічильник та натисніть **Застосувати сценарій**. Відкриті клієнти оновлюють показники кожні 15 секунд. Ремонт, простій і час повернення адміністратор задає окремо в картці Printer Monitoring. [Профілі, запуск Collector та IPP](modules/Printers/README.md)

У профілі відкрийте секцію **Оформлення** й оберіть світлу або темну мініатюру. Вибір зберігається на цьому пристрої. На екрані входу також є перемикач теми. На вузькому екрані кнопка **Меню** відкриває бічну навігацію. Адміністратор може тимчасово призупинити звичайний доступ у системних налаштуваннях. У цьому режимі чинні сеанси користувачів та передавання телеметрії також підпорядковуються обмеженню.

## Дистрибутиви

Щоб перевірити універсальний пошук, відкрийте **Task Manager → Нова заявка**, введіть `@` у тексті опису, виберіть категорію або уточніть назву й виберіть об’єкт мишею або клавішею Enter. Згадування з назвою та іконкою з’явиться в тексті опису. Поставте курсор відразу після нього й натисніть Backspace, щоб відкрити пошук знову. Виділений фрагмент можна видалити разом зі згадуваннями. Адміністратор може створити групу в розділі **Групи доступу** й призначити її в профілі користувача. [Перевірка RC.3](docs/rc3.md) · [Collector на робочому ноутбуці](modules/Printers/COLLECTOR-FIELD-GUIDE.md)

У приватному випуску є автономні Windows x64 Desktop і Printer Collector із графічним симулятором, сервер для Linux x64, чотири робочі пакети `.acmod`, тестові пакети ReferenceFixture і ShellFixture для перевірки пошуку та розширень оболонки, комплект розгортання та `SHA256SUMS.txt`. Для нового ПК розпакуйте Desktop ZIP і відкрийте `AdminCore.Desktop.exe`. Адреса поточної інсталяції — `https://130.61.220.57`. Симулятор відкривається через `AdminCore.PrinterSimulator.exe` з робочим профілем `fleet.oci.json` поруч. Йому потрібен окремий обліковий запис Collector. У локальній інсталяції службові дані може підставити ярлик. [Інструкція для іншого ПК](modules/Printers/README.md)

## Демонстрація центру сповіщень

У ручному режимі створіть заявку під звичайним користувачем. Відкрийте дзвіночок під іншим активним обліковим записом, який має доступ до центру, перегляду й обробки заявок. У ньому з’явиться **Нова заявка потребує опрацювання**. За успішного автоматичного призначення повідомлення про призначення отримає відповідальний.

Дзвіночок показує непрочитані повідомлення. Галочка праворуч позначає рядок прочитаним, натискання самого рядка відкриває дозволений об’єкт. Подвійна галочка позначає прочитаним увесь перелік. Для попередніх повідомлень і фільтрації відкрийте **Уся історія сповіщень**. Категорії та режим доставки у Windows доступні в профілі.

Під час чистого встановлення Notifications звичайні активні користувачі отримують дозвіл на власний центр. Нові облікові записи отримують його під час створення. Для наявної інсталяції RC.4 збережено попередні права. Адміністратор може вирішити питання окремого користувача в редакторі дозволів. [Контракт початкових дозволів і міграції](docs/rc4-contract.md)

## Збірка та перша локальна інсталяція

Потрібні Windows, PowerShell 7, .NET SDK 10, Node.js/npm і WSL Ubuntu з PostgreSQL 16+ та `pg_createcluster`. Сценарій встановлює залежності з NuGet/npm та збирає сервер, оболонки, модулі й інструменти принтерів. Із кореня репозиторію у PowerShell 7 виконайте

```powershell
./deployment/Build.ps1
./deployment/Local.ps1 Prepare
./deployment/New-OperatorCredential.ps1 local-admin operator
./deployment/New-OperatorCredential.ps1 local-user demo
./deployment/New-OperatorCredential.ps1 local-collector printer-collector
./deployment/Local.ps1 CreateAdmin
./deployment/Local.ps1 Run
```

Створення облікових даних і адміністратора потрібне лише для нової інсталяції. PostgreSQL працює в окремому кластері `admincore_dev` на порту 55432. Для наступного запуску використайте `Run`. У другому вікні PowerShell встановіть модулі та зареєструйте демонстраційні пристрої

```powershell
$base = 'http://127.0.0.1:5080'
$store = "$env:LOCALAPPDATA/AdminCore/operator"
$a = Import-Clixml "$store/local-admin.xml"
$d = Import-Clixml "$store/local-user.xml"
$c = Import-Clixml "$store/local-collector.xml"
$packages = foreach ($module in 'Notes','Tasks','Printers','Notifications') {
    $v = (Get-Content "modules/$module/manifest.json" -Raw | ConvertFrom-Json).version
    "artifacts/final/modules/$module-$v.acmod"
}
./deployment/Install-Package.ps1 -Server $base -Admin $a -Package $packages
./deployment/Initialize-Demo.ps1 -Server $base -Admin $a -Demo $d -Collector $c
$config = (Resolve-Path modules/Printers/collector/fleet.local.json).Path
./deployment/Initialize-PrinterSimulatorFleet.ps1 -Config $config -Credential $a
$tools = (Resolve-Path artifacts/final/printer-tools-2.1.0-win-x64).Path
./deployment/Start-PrinterSimulator.ps1 -Executable "$tools/AdminCore.PrinterSimulator.exe" -Config $config -CredentialFile "$store/local-collector.xml" -ExpectedServer $base
```

Відкрийте [локальний Web](http://127.0.0.1:5080/) або запустіть `artifacts/final/desktop-win-x64/AdminCore.Desktop.exe` з адресою локального сервера. Новий модуль можна імпортувати і через **Керування модулями** в адміністративному інтерфейсі. Збірку з дерева Git виконує `Build.ps1`. Для Windows Setup використайте `deployment/windows/Build-Setup.ps1`, для нативного серверного каталогу з перевіреним інсталятором — `deployment/Stage-NativeRelease.ps1`. Для комплектування 2.1.1 покладіть перевірені дистрибутиви попереднього випуску в `artifacts/release-2.1.0`. `Stage-NativeRelease.ps1` додає оригінальний Setup 2.1.0 до Linux-збірки. `Package-Release.ps1` використовує оригінальні Windows-архіви й модулі та записує окремий набір файлів у `artifacts/release-2.1.1`. Збірки з різних комітів можуть мати різні контрольні суми через метадані складання.

## Сервер Ubuntu

Для розгортання з готових файлів випуску розпакуйте `AdminCore-Deployment-2.1.1.zip` на операторському ПК. Розпакуйте `AdminCore-Server-2.1.1-linux-x64.tar.gz` у підкаталог `artifacts/patch211/native-server` цього комплекту або передайте абсолютний шлях до розпакованого сервера через `-PublishDirectory` у команді нижче. Пакети `.acmod` імпортують через адміністративний клієнт після запуску. Для повторної збірки завантажте повне дерево Git відповідного тега. Перед оновленням чинної інсталяції створіть резервну копію.

Розгортання використовує наявний виділений PostgreSQL 16+, ASP.NET Core Runtime 10, Caddy, systemd та SSH-користувача з `sudo`. На OCI служба працює як ОС-користувач `admincore`. Ядро та provisioner підключаються через локальний Unix-сокет із peer-автентифікацією, модуль підключається до своєї БД на loopback через SCRAM. Скрипт підготовки змінює права підключення PUBLIC до службових БД виділеного кластера.

```powershell
$target = @{
    Target = 'ubuntu@130.61.220.57'
    IdentityFile = "$env:USERPROFILE/.ssh/admincore_oci_ed25519"
    KnownHosts = "$env:USERPROFILE/.ssh/admincore_oci_known_hosts"
}
$release = "admincore-211-$(Get-Date -Format yyyyMMddHHmmss)"
./deployment/Deploy.ps1 @target -Release $release -Prepare -SwitchCaddy
```

Для оновлення програми достатньо `./deployment/Deploy.ps1 @target -Release $release` з новим ідентифікатором. На іншому сервері підставте його SSH-адресу та перевірений файл host keys, задайте його домен і відповідну політику TLS у `deployment/Caddyfile` перед першим перемиканням. Ключі та сертифікати OCI для цього не потрібні. Поточний Caddyfile використовує ACME-профіль для IP-сертифіката.

На новому сервері один раз створіть адміністратора. На Windows підготуйте DPAPI-облікові дані й передайте пароль через стандартний ввід SSH. На ідентичному підготовленому хості використовуйте такі команди.

```powershell
./deployment/New-OperatorCredential.ps1 oci-admin operator
$cred = Import-Clixml "$env:LOCALAPPDATA/AdminCore/operator/oci-admin.xml"
$sshArgs = @('-o','BatchMode=yes','-o','StrictHostKeyChecking=yes','-o',"UserKnownHostsFile=$($target.KnownHosts)",'-i',$target.IdentityFile)
$cred.GetNetworkCredential().Password | ssh @sshArgs $target.Target "sudo -nu admincore sh -c 'set -a; . /etc/admincore/server.env; exec dotnet /srv/admincore/current/AdminCore.Server.dll create-admin operator'"
```

Для адресної заміни пароля адміністратора через ОС використовуйте `rotate-admin` замість `create-admin`. Операція відкликає активні сеанси цього адміністратора. Публічної реєстрації немає. Для звичайних користувачів працює `New-PlatformUser.ps1` та захищений `POST /api/admin/users`.

## Резервна копія і перенесення

Встановіть `age` на операторському ПК, наприклад через `winget install -e --id FiloSottile.age`. З PowerShell 7 виконайте `./deployment/Backup.ps1 @target`. На час узгодженого дампа скрипт коротко зупиняє службу AdminCore. Після знімка він відновлює службу. Готовий зашифрований архів потрапляє до `%LOCALAPPDATA%/AdminCore/backups`. Приватний ключ розшифрування лежить у `%LOCALAPPDATA%/AdminCore/operator/backup.agekey` під ACL оператора. Для перенесення збережіть ключ в окремому приватному місці. Git та файли випуску містять вихідний код, готові збірки й конфігурації розгортання. Дані БД зберігаються в приватному архіві.

Для розшифрування в приватній директорії виконайте `age -d -i <backup.agekey> -o <backup.tar.gz> <backup.tar.gz.age>`. Далі дотримуйтесь [інструкції відновлення](docs/restore.md).
