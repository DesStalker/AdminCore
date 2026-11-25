# AdminCore

Модульна платформа централізованого адміністрування. Етап 1 містить Kernel API v1, Web і Windows-клієнти, незалежний демонстраційний пакет Notes та сценарії розгортання і відновлення.

[Звіт Етапу 1](docs/stage-1.md) · [Контракт Kernel](docs/module-contract.md) · [Приклад модуля](modules/Notes/README.md) · [Відновлення](docs/restore.md)

## Демонстрація на OCI

1. На підготовленому ПК відкрийте `credentials.txt` у корені директорії AdminCore. Це локальний файл для демонстрації. У ньому поле `server` містить адресу сервера, а в секціях `[demo]` і `[operator]` наведено `login` та `password` відповідних користувачів. Відкрийте [AdminCore Web](https://130.61.220.57/) і введіть дані із секції `[demo]`.

2. Відкрийте **Нотатки**, введіть текст і натисніть **Зберегти**. Сервер уже містить по одному запису з кожного клієнта.
3. На робочому столі Windows двічі натисніть ярлик **AdminCore Desktop** (`AdminCore Desktop.lnk`). Він відкриває клієнт з адресою OCI `https://130.61.220.57`. Увійдіть з даними тієї самої секції `[demo]`. Для прямого запуску EXE виконайте команду з кореня директорії AdminCore. На іншому ПК з Windows x64 можна запустити клієнт із розпакованого архіву приватного випуску `v1.0.0-stage1`.

   ```powershell
   .\artifacts\desktop-win-x64\AdminCore.Desktop.exe --server https://130.61.220.57
   ```

4. Виберіть **Нотатки** в меню Desktop, прочитайте запис і збережіть відповідь. У вебкомпоненті натисніть **Оновити список**.
5. Для демонстрації станів відкрийте окремий браузерний сеанс і ввійдіть з даними секції `[operator]`. У **Керуванні модулями** вимкніть Notes. Оновіть каталог звичайного користувача. Повторне ввімкнення і оновлення повертають записи. Імпорт із нуля демонструйте на новій локальній інсталяції. У робочій OCI-інсталяції повторний імпорт того самого ID повертає конфлікт.
6. Щоб викликати публічну функцію через Kernel, виконайте в PowerShell із кореня директорії AdminCore наведені команди. Вони входять як користувач із секції `[demo]`, показують кількість збережених нотаток і завершують сеанс. Якщо модуль вимкнений, маршрут брокера поверне HTTP 503.

   ```powershell
   $base = 'https://130.61.220.57'
   $section = ''
   $demo = @{}
   foreach ($line in (Get-Content -LiteralPath .\credentials.txt -Encoding utf8)) {
       if ($line -match '^\s*\[([^\]]+)\]\s*$') { $section = $Matches[1]; continue }
       if ($section -eq 'demo' -and $line -match '^\s*(login|password)\s*=(.*)$') {
           $demo[$Matches[1]] = $Matches[2]
       }
   }
   if (!$demo.login -or !$demo.password) { throw 'Перевірте секцію [demo] у credentials.txt.' }
   $body = @{username=$demo.login; password=$demo.password} | ConvertTo-Json
   $session = Invoke-RestMethod "$base/api/auth/login" -Method Post -Body $body -ContentType application/json -MaximumRedirection 0
   $headers = @{Authorization="Bearer $($session.token)"; 'X-AdminCore-Api'='1'}
   try { Invoke-RestMethod "$base/api/broker/notes/notes.count" -Method Post -Headers $headers -ContentType application/json -Body '{}' }
   finally { $null = Invoke-RestMethod "$base/api/auth/logout" -Method Post -Headers $headers }
   ```

## Збірка на Windows

Потрібні .NET SDK 10, Node.js з npm, PowerShell 7 та доступ до NuGet/npm. Команда спершу збирає оболонки, потім окремо пакує Notes.

```powershell
./deployment/Build.ps1
```

Сервер для Ubuntu розміщується в `artifacts/server-linux-x64`, локальний сервер у `artifacts/local`, автономний Windows-клієнт у `artifacts/desktop-win-x64`. Для розробки лише модуля достатньо `dotnet msbuild modules/Notes/Notes.Package.proj`. Результат — `artifacts/Notes-1.0.0.acmod`. SHA-256 для розповсюджених збірок наведено у файлі контрольних сум приватного випуску. Нова збірка може мати інші часові мітки ZIP та метадані Git.

## Перша локальна інсталяція

У WSL Ubuntu потрібен PostgreSQL 16+ з утилітою `pg_createcluster`. На Ubuntu з відповідною версією в стандартному репозиторії достатньо `sudo apt install postgresql`. Наступні команди виконуються в PowerShell 7 після збірки. Вони створюють окремий кластер `admincore_dev` на порту 55432, службові ролі й перший обліковий запис платформи.

```powershell
./deployment/Local.ps1 Prepare
./deployment/New-OperatorCredential.ps1 local-admin operator
./deployment/New-OperatorCredential.ps1 local-user demo
./deployment/New-OperatorCredential.ps1 local-viewer viewer
./deployment/Local.ps1 CreateAdmin
./deployment/Local.ps1 Run
```

Залиште останню команду запущеною. В іншому PowerShell створіть користувачів. `demo` зможе відкривати Notes після встановлення, `viewer` призначено для перевірки відмови в доступі.

```powershell
$store = "$env:LOCALAPPDATA/AdminCore/operator"
./deployment/New-PlatformUser.ps1 http://127.0.0.1:5080 "$store/local-admin.xml" "$store/local-user.xml" notes.use
./deployment/New-PlatformUser.ps1 http://127.0.0.1:5080 "$store/local-admin.xml" "$store/local-viewer.xml"
```

Відкрийте [локальний Web](http://127.0.0.1:5080/), увійдіть як `operator` і виберіть **Керування модулями → Імпорт модуля**. Виберіть `Notes-1.0.0.acmod`. Для подальшого запуску достатньо `./deployment/Local.ps1 Run`. Кеш Desktop, установлені компоненти локального сервера й облікові дані лежать поза репозиторієм у різних підкаталогах `%LOCALAPPDATA%/AdminCore`.

## Сервер Ubuntu

Розгортання використовує наявний виділений PostgreSQL 16+, ASP.NET Core Runtime 10, Caddy, systemd та SSH-користувача з `sudo`. На OCI служба працює як ОС-користувач `admincore`. Ядро та provisioner підключаються через локальний Unix-сокет із peer-автентифікацією, модуль підключається до своєї БД на loopback через SCRAM. Скрипт підготовки змінює права підключення PUBLIC до службових БД виділеного кластера.

```powershell
$target = @{
    Target = 'ubuntu@130.61.220.57'
    IdentityFile = "$env:USERPROFILE/.ssh/admincore_oci_ed25519"
    KnownHosts = "$env:USERPROFILE/.ssh/admincore_oci_known_hosts"
}
$release = "stage1-$(git rev-parse --short=12 HEAD)-$(Get-Date -Format yyyyMMddHHmmss)"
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
