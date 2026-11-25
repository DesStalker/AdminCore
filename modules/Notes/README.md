# Контракт демонстраційного модуля

Notes показує повний шлях запису з браузера або нативного вікна до PostgreSQL. Серверний клас `NotesModule` перевіряє текст, виконує параметризований SQL і повертає JSON обом клієнтам. Назву в меню, точки входу та дозвіл Kernel читає з `manifest.json`.

## Самостійне збирання

З кореня репозиторію за наявності .NET SDK 10 і Node.js із npm виконайте

```sh
dotnet msbuild modules/Notes/Notes.Package.proj -t:Pack
```

Результат — `artifacts/Notes-1.0.0.acmod`. Команда збирає дві бібліотеки модуля та їхні контракти, компілює вебкомпонент за допомогою зафіксованої версії TypeScript і створює ZIP. Імпорт доступний з розділу «Керування модулями» вебоболонки. Після імпорту користувач із дозволом `notes.use` бачить «Нотатки» у меню. Відкрита оболонка отримує актуальний каталог після оновлення.

```text
manifest.json
backend/Notes.Backend.dll
database/init.sql
desktop/Notes.Desktop.dll
web/notes.js
```

| Компонент | Контракт |
|---|---|
| Backend | `AdminCore.Contracts.IAdminCoreModule` реєструє словники `Actions` та `Capabilities`. Обробник отримує `ModuleCall`, вхідний `JsonElement` і токен скасування. Створені під час встановлення облікові дані в `ModuleCall.ConnectionString` стосуються БД цього модуля. |
| Web | Самодостатній ES-модуль реєструє тег `ac-notes`. Перед підключенням елемента оболонка встановлює його властивість `client` з методом `invoke<T>(action, input?)`. Декларації містяться в `src/AdminCore.Web/contracts/module-api.d.ts`. |
| Desktop | Клас `Notes.Desktop.NotesView` реалізує `IDesktopModule.CreateView(IModuleClient)` і створює нативний Avalonia Control. Метод `IModuleClient.InvokeAsync<T>` викликає спільний API. |
| Database | `database/init.sql` створює таблицю `notes` з ідентифікатором, текстом і часом створення. Kernel запускає скрипт під окремою роллю модуля у його БД. |

## Дані й публічна функція

| Метод і шлях | Вхідний JSON | Результат |
|---|---|---|
| `POST /api/modules/notes/actions/create` | `{"text":"Запис з Web"}` | Створений об’єкт із полями `id`, `text` і `createdAt` |
| `POST /api/modules/notes/actions/list` | `{}` | До 100 останніх записів, від найбільшого `id` |
| `POST /api/broker/notes/notes.count` | `{}` | Об’єкт `{"count":N}` із загальною кількістю записів |

Для цих запитів потрібні заголовки `Authorization: Bearer <token>`, `X-AdminCore-Api: 1` та `Content-Type: application/json`. Сервер обрізає пробіли на краях тексту. Максимальна довжина — 4000 кодових одиниць UTF-16. Дата створення надходить від PostgreSQL і передається в UTC. Клієнти показують час у власному часовому поясі.

Інший серверний модуль може скористатися публічною функцією у своєму обробнику

```csharp
var totals = await call.Broker.InvokeAsync(
    "notes", "notes.count", JsonSerializer.SerializeToElement(new { }), ct);
long count = totals.GetProperty("count").GetInt64();
```

Kernel перевіряє поточного користувача та стан цільового модуля при кожному такому виклику. Вимкнений модуль повертає HTTP 503, відсутній модуль або незареєстрована операція — 404, відсутній дозвіл — 403. Повторне ввімкнення повертає доступ до попередніх записів.
