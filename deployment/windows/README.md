# AdminCore Desktop для Windows x64

Завантажте **AdminCore Desktop** зі сторінки входу або з головної сторінки вашого сервера. У приватному випуску цей самий файл має назву `AdminCore-Desktop-2.1.0-win-x64-Setup.exe`. Поруч із посиланням на сервері вказано SHA-256. У випуску GitHub його також можна звірити з `SHA256SUMS.txt`.

1. Відкрийте Setup від імені звичайного користувача. Початковий каталог — `%LOCALAPPDATA%\Programs\AdminCore Desktop`. Інсталятор містить автономну збірку .NET і Avalonia.
2. Якщо профіль ще не збережено, введіть HTTPS-адресу вашого AdminCore або залиште поле порожнім до першого входу. Локальний сервер може використовувати `http://localhost:порт` або `http://127.0.0.1:порт`.
3. За потреби оберіть «Створити ярлик на робочому столі». У меню «Пуск» з’явиться **AdminCore Desktop**. У формі входу можна змінити сервер. Після успішного входу клієнт запам’ятає вибір.

Для оновлення закрийте Desktop та відкрийте новий Setup під тим самим користувачем. Інсталятори з тим самим `AppId=AdminCore.Desktop` оновлюють зареєстровану інсталяцію. Тема, остання адреса, ім’я користувача та геометрія вікна зберігаються поза каталогом програми в `%LOCALAPPDATA%\AdminCore\Desktop`. При переході з portable-версії новий Setup використовує цей самий профіль. Видаляйте встановлений застосунок через **Параметри → Програми → Інстальовані програми → AdminCore Desktop → Видалити**.

Прототип поширюється з **непідписаним** інсталятором. Windows може показати попередження про невідомого видавця. Поширюйте файл через довірену адресу вашого сервера та перевіряйте контрольну суму. Для запуску без встановлення розпакуйте portable ZIP і відкрийте `AdminCore.Desktop.exe`.

## Збирання

На Windows потрібні готовий self-contained publish для `win-x64`, PowerShell 7 і Inno Setup 6. Перевірений компілятор — 6.7.3. З кореня репозиторію виконайте

```powershell
winget install --id JRSoftware.InnoSetup --version 6.7.3 --exact --scope user
./deployment/windows/Build-Setup.ps1 -DesktopDist artifacts/final/desktop-win-x64 -OutputDirectory artifacts/final
```

Для тихого постачання доступні стандартні параметри Inno та необов’язковий `/SERVER=https://admincore.example.org`. Початкова адреса записується лише у новий профіль. Інсталятор використовує користувацький режим `lowest` і реєструється в HKCU. [Права процесу встановлення](https://jrsoftware.org/ishelp/topic_setup_privilegesrequired.htm) · [Ідентичність оновлення](https://jrsoftware.org/ishelp/topic_setup_appid.htm)
