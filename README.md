# AdminCore

Модульна платформа для заявок, моніторингу принтерів та адміністрування користувачів. Поточна версія ядра — 2.0.0. Сервер працює на Ubuntu з PostgreSQL. До нього підключаються браузерний та нативний Windows-клієнти.

[Звіт Етапів 2–4](docs/stages-2-4.md) · [Контракт модулів](docs/module-contract.md) · [Task Manager](modules/Tasks/README.md) · [Printer Monitoring і Collector](modules/Printers/README.md) · [Відновлення](docs/restore.md) · [Архівний звіт Етапу 1](docs/stage-1.md)

## Демонстрація на OCI

1. Відкрийте [AdminCore Web](https://130.61.220.57/) або ярлик **AdminCore Desktop** на робочому столі Windows. На підготовленому ПК адреса, логіни та паролі лежать у локальному `credentials.txt` у корені проєкту. Для звичайної роботи використовуйте секцію `[demo]`, для адміністрування — `[operator]`. Прямий запуск Windows-клієнта з кореня проєкту:

   ```powershell
   .\artifacts\desktop-release-win-x64\AdminCore.Desktop.exe --server https://130.61.220.57
   ```

2. Під `demo` відкрийте **Моніторинг принтерів**, виберіть **Демонстраційний принтер** та **Повідомити про проблему**. У формі модуля **Заявки** вже буде вибрано цей принтер. Заповніть опис, виберіть пріоритет і підтвердьте створення. Ця сама форма доступна безпосередньо з меню **Заявки**.
3. Під `operator` в іншому клієнті відкрийте заявку, її автора й історію. Призначте відповідального, змініть статус і додайте коментар. Поверніться до `demo` та оновіть заявку. Для демонстрації без запису на OCI вже збережена завершена заявка №1.
4. У профілі можна перемикати тему. Адміністративний інтерфейс дозволяє створювати й редагувати облікові записи, призначати права за модулями, оновлювати пакети, вмикати та вимикати встановлені модулі. Зміни каталогу та прав оболонки перевіряють кожні 15 секунд.
5. Демонстраційний принтер має джерело **Симулятор**. Щоб поновити його дані, на підготовленому операторському ПК виконайте `./deployment/Run-DemoCollector.ps1 -Once` у PowerShell 7 з кореня проєкту. Без прапорця `-Once` процес надсилає зразки періодично, доки його не зупинять. Якщо зразок старший за п’ять хвилин, доступність стає невідомою. Для фізичного принтера Collector підтримує режим `collect` із явно заданою IPP/IPPS-адресою. [Конфігурація та показники](modules/Printers/README.md)

## Збірка та незалежні пакети

На Windows потрібні .NET SDK 10, PowerShell 7, Node.js/npm і доступ до NuGet/npm. З кореня репозиторію запустіть:

```powershell
./deployment/Build.ps1
```

Збірки потрапляють до `artifacts/server-linux-x64`, `artifacts/local`, `artifacts/desktop-release-win-x64` і `artifacts/collector-win-x64`. Окремо з’являються `Notes-1.1.0.acmod`, `Tasks-1.0.1.acmod` та пакет `Printers-*.acmod` версії з його маніфесту. Для перевипуску одного модуля достатньо його `*.Package.proj`, наприклад `dotnet msbuild modules/Tasks/Tasks.Package.proj`. Windows-дистрибутиви автономні. Готові перевірені пакети та SHA-256 доступні у [приватному випуску](https://github.com/DesStalker/AdminCore/releases/tag/v2.0.0-stages2-4). Локальний файл паролів і резервні копії виключені з дистрибутивів.

## Перша локальна інсталяція

У WSL Ubuntu встановіть PostgreSQL 16+ з `pg_createcluster`. На Ubuntu з відповідною версією в стандартному репозиторії достатньо `sudo apt install postgresql`. Після збірки виконайте в PowerShell 7:

```powershell
./deployment/Local.ps1 Prepare
./deployment/New-OperatorCredential.ps1 local-admin operator
./deployment/New-OperatorCredential.ps1 local-user demo
./deployment/New-OperatorCredential.ps1 local-collector printer-collector
./deployment/Local.ps1 CreateAdmin
./deployment/Local.ps1 Run
```

Підготовка створює виділений кластер `admincore_dev` на порту 55432. Для вже підготовленої локальної інсталяції досить команди `Run`. У другому вікні PowerShell встановіть пакети й підготуйте демонстраційні облікові записи:

```powershell
$base = 'http://127.0.0.1:5080'
$store = "$env:LOCALAPPDATA/AdminCore/operator"
$a = Import-Clixml "$store/local-admin.xml"
$d = Import-Clixml "$store/local-user.xml"
$c = Import-Clixml "$store/local-collector.xml"
$pv = (Get-Content modules/Printers/manifest.json -Raw | ConvertFrom-Json).version
./deployment/Install-Package.ps1 -Server $base -Admin $a -Package 'artifacts/Notes-1.1.0.acmod','artifacts/Tasks-1.0.1.acmod',"artifacts/Printers-$pv.acmod"
./deployment/Initialize-Demo.ps1 -Server $base -Admin $a -Demo $d -Collector $c
./deployment/Run-DemoCollector.ps1 -Profile local -Once
```

[Відкрити локальний Web](http://127.0.0.1:5080/). Адміністративна форма підтримує ті самі імпорт і оновлення пакетів. Для встановлення ярлика на підготовленому Windows-ПК використовуйте `deployment/Set-DesktopShortcut.ps1`. На новому ПК дистрибутив Desktop можна розпакувати у власну директорію й вказати повний шлях до EXE параметром `-Executable`.

## Сервер Ubuntu

Розгортання використовує наявний виділений PostgreSQL 16+, ASP.NET Core Runtime 10, Caddy, systemd та SSH-користувача з `sudo`. На OCI служба працює як ОС-користувач `admincore`. Ядро та provisioner підключаються через локальний Unix-сокет із peer-автентифікацією, модуль підключається до своєї БД на loopback через SCRAM. Скрипт підготовки змінює права підключення PUBLIC до службових БД виділеного кластера.

```powershell
$target = @{
    Target = 'ubuntu@130.61.220.57'
    IdentityFile = "$env:USERPROFILE/.ssh/admincore_oci_ed25519"
    KnownHosts = "$env:USERPROFILE/.ssh/admincore_oci_known_hosts"
}
$release = "admincore-$(git rev-parse --short=12 HEAD)-$(Get-Date -Format yyyyMMddHHmmss)"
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
