# Этап 8.1. Долги и готовность к апробации

*Срок по плану — до начала апробации (15.02.2027), веха `v0.9.1`. Часть A — ревизия без исправлений (трассировка требований, доступ и безопасность, надёжность и данные) и остановка с решением автора; часть B — долги до пилота из `ideas.md` и исправления по ревизии; часть C — предварительный прогон раздела 7 ПМИ и итог готовности. Задание — внутренний документ автора и в репозиторий не входит.*

---

## Часть A

### A1. Разбор ideas.md и трассировка требований (30.11.2026)

**Сделано.** Четыре идеи группы «Снять» перенесены в `ideas-done.md` с причиной. Создан `docs/traceability.md`: строка на каждое из 155 требований FR и NFR (контур, статус, где сделано, решение или отступление) и таблица UC-01…UC-10. Тест `TraceabilityTests` проверяет: каждый идентификатор из `ВКР_2_Требования.md` встречается ровно один раз, статус взят из списка, сценарии идут по порядку. Проверка мутацией: без строки или с чужим статусом тест падает. Статус ставился по коду и тестам. Сверку вели семь субагентов, каждый по своей группе требований; спорные статусы приведены к одному правилу. «Вне этапа» в задании — это не решение отложить. Решение — только явное «перспектива» автора.

**Статусы (155):** сделано — 60; сделано иначе — 27; частично — 24; нет — перспектива по решению — 20; нет — решения нет — 14; сверх проекта — 2 (FR-DOC-21 рисунки, FR-REV-09 напоминания); замер — A3 — 8 (NFR-REL-01, NFR-REL-08, NFR-PER-01, 02, 05, 06, 07, NFR-SUP-03).

**«Нет — решения нет» — для остановки A3:**
- доступ и журнал: FR-AUTH-05 (выхода по бездействию нет, токен обновляется молча), FR-AUTH-06 (входы и неудачные попытки не журналируются);
- администрирование: FR-ADM-03 (восстановления удалённых нет), FR-ADM-05 (системных метрик нет);
- поиск и отчёты: FR-SEA-01, FR-SEA-02, NFR-PER-09, FR-REP-01, FR-REP-02;
- документы: FR-DOC-13 (сравнения версий нет), FR-GEN-08 (пакетной отправки нет);
- сопровождение: NFR-SUP-05 (Serilog и отдельного журнала критических событий нет), NFR-SUP-07 (CI нет); в задании этапа 8 оба — «вне этапа», это не решение;
- NFR-REL-07: повторов нет ни у одной задачи, повторы печати добавляет B1.

**«Частично» — для остановки A3** (чего не хватает — в трассировке):
- FR: FR-ADM-01 (удаления учётной записи нет), FR-TPL-10 и NFR-SUP-10, NFR-SCA-04 (новый тип требует правки ядра), FR-TPL-11 (при публикации нет проверки полей и часов), FR-DOC-04 (обязательность видна только после проверки), FR-DOC-06 (нет подтверждения перед отправкой), FR-DOC-09 (нет просмотра версий и списка изменённых полей), FR-DOC-10 (нет предпросмотра шаблона с тестовыми данными), FR-REV-01 (нет фильтров очереди);
- NFR: USA-01, 02, 10 (не проверялись браузеры, экраны и WCAG), USA-03 (нет Dashboard), USA-06, USA-07 (закрывает B2), SUP-02 (OpenAPI — только в Development, без описаний; идея из ревизии), SUP-06 (пределы — константами), SEC-05, 07, 08 (ревизии A2 и A3), SCA-02, SCA-05, LOC-03 (числа в клиенте — с точкой).

**Отступления, которых нет в таблице плана (правка главы 2):**
- NFR-REL-07 — импорт без повторов (решение этапа 2);
- FR-GEN-05 и NFR-PER-04 — пакетная печать отложена заданием этапа 5;
- FR-HLP-01 и NFR-USA-08 — мастер первого входа — перспектива (решение 23.11, записано только в плане);
- FR-ADM-08 — структуру типа ведёт разработчик файлами ядра, редактора у администратора нет (этап 3);
- FR-TPL-11 — при публикации шаблона проверяются план, файл оформления, закладки и лист согласования (этап 3);
- FR-DOC-10 — роль чернового предпросмотра выполняет редактор (этап 5, B7);
- FR-VAL-01, FR-VAL-03 — часы сверяются по виду занятий и семестру, матрица задана на уровне компетенций (этап 5, B2);
- FR-REV-13 — назначенный подписант действует только в электронном круге (этап 6.1);
- UC-01 — импорт отдельно от создания шаблона (этапы 2–3);
- UC-04 и UC-06 — правка документа на доработке не возвращает его в «Черновик» (этап 5).

**Замечено попутно, без проверки — в A2/A3:** `ScalarInput` разбирает числа в инвариантной культуре. Балл «2,5» в ФОС может прочитаться как 25.

### A2. Ревизия кода: доступ и безопасность (01.12.2026)

**Охранные тесты:** `EndpointAccessGuardTests` (все точки хоста имеют политику либо входят в явный перечень открытых; анонимный запрос к закрытой точке даёт 401 или 302 на `/Account/Login` для `ImageReaders`) и `ResourceAccessGuardTests` (чужие документ, файл, рисунок, замечание, уведомление, задача печати и история возвращают 403/404, в т. ч. при подстановке чужих ID в маршрут своего документа) — пройдены. Вне Development OpenAPI, Swagger и стек ошибок выключены; секретов в репозитории и образе нет; внешних адресов в клиенте и справке нет (`NFR-SEC-09`); `nginx` держит TLS 1.2/1.3, редирект 80→443 и лог без строки запроса.

| Область и место | Что не так | Риск для пилота | Предложение |
|---|---|---|---|
| `ImagesModule.Upload` (`ImagesModule.cs:40`) | Отбрасывается `DocumentEditScope`: при `PlanOnly` (админ на проверке/принято, методист на принято) можно грузить рисунки | до пилота | Проверять `scope is Content or ContentAndPlan`, как в разделах |
| `DocumentAccess.cs:48`, `DocumentVisibility.cs:25` | Бывший согласующий сохраняет чтение документа, замечаний и рисунков после отклонения/возврата до нового `Accept` | после пилота | Ограничить `IsSignatory` статусами `Approval`/`Approved`/`Archived` |
| `TemplatesModule.cs:29-32` | `GET /api/templates` и `/{id}` отдают всем вошедшим и черновики/архив шаблонов | после пилота | Преподавателю и утверждающему отдавать только `published` |
| `Program.cs:99` | Задана `DefaultPolicy`, а не `FallbackPolicy`; `SetUserInfoEndpointUris` (`:64`) без обработчика | после пилота | Поставить `FallbackPolicy` (прикрыто `EndpointAccessGuardTests`); убрать лишний URI |
| Разбор DOCX/XLSX (`DocxBookmarks.cs:49`, `Competence*Reader.cs`, `PlanReader.cs`, `EmployeesReader.cs`), `WordTables.cs:48` | Нет ограничений на размер распаковки/число записей ZIP (риск OOM/zip-бомбы, в т. ч. синхронно при загрузке шаблона); `gridSpan` в DOCX не ограничен | до пилота | Проверять `ZipArchive` до открытия (порог размера и записей) и ограничить `gridSpan` |
| `ImportsModule.cs:95`, `TemplatesModule.cs:124`, `DirectoryModule.cs:153` | `ReadFormAsync` без `try/catch` (500 вместо 422); на `/api/imports` нет `RequestSizeLimit` (3×10 МБ > ~28,6 МБ Kestrel); нет проверки MIME/сигнатуры ZIP; `Path.GetFileName` на Linux не режет `\` | до пилота | Общий разбор формы (422/413), увеличить `RequestSizeLimit`, проверять сигнатуру ZIP и нормализовать имя |
| `RichTextSanitizer.cs:103`, `TemplateDefaults.cs:79`, `rpdfos-table-logic.js:361` | Ранний выход в `Images()` пропускает `src`/`alt` не на `<img>`; умолчания шаблона и вставка в редакторе до сохранения не прогоняются через белый список | после пилота | Убрать ранний выход `Images()`; санитизировать `richtext` в умолчаниях |
| Антивирус (`NFR-SEC-05`) | Антивирусной проверки загрузок нет | после пилота | Зафиксировать отступление в гл. 2 или подключить ClamAV после пилота |
| Отзыв сеансов (`Program.cs:44`, `ConnectModule.cs:38,96`, `UsersModule.cs:112,191`, `AccountPasswords.cs`) | Refresh-токены OpenIddict не отзываются при смене/сбросе пароля, блокировке и смене ролей; `SecurityStampValidator` — 30 мин (окно для `/hangfire` и рисунков); `/connect/authorize` не проверяет `IsLockedOutAsync`; неактивный `Employee` входит в `AppUser` | до пилота | Отзывать токены OpenIddict по `sub`, снизить `ValidationInterval` (1–5 мин), проверять `CanSignInAsync` на `/connect/authorize` |
| `/Account/ChangePassword` (`ChangePassword.cshtml.cs:38-67`), `Login.cshtml.cs:53` | Принимает POST без проверки `MustChangePassword`; разные сообщения на неверный пароль / отключение / блокировку раскрывают наличие учётной записи | после пилота | Требовать `MustChangePassword == true`; унифицировать отказ входа |
| Политика паролей и защита от перебора (`Program.cs:47-48`) | `RequiredUniqueChars` по умолчанию `1` (`Aaaaaaa1!`); нет rate limit на вход, сброс пароля и `/connect/token` | после пилота | `RequiredUniqueChars = 4`; ограничить частоту запросов в `nginx`/API |
| `EmailChanges.cs:108,160` | Смена/сброс пароля не отменяет начатую смену email; первая ссылка не проверяет `IsDisabled`; смена адреса не крутит `SecurityStamp` | после пилота | Сбрасывать `EmailChangeRequest` и крутить `SecurityStamp` |
| `FR-AUTH-05` (`RpdFos.Web`, `NotificationFeed.cs:24`) | Выхода по бездействию нет; опрос уведомлений раз в минуту обновляет токен даже при простое | решение в A3 | На остановке A3 решить: перспектива или доработка |
| Заголовки ответа (`deploy/nginx/templates/default.conf.template`, `Program.cs`) | Нет `Strict-Transport-Security`, `X-Content-Type-Options: nosniff`, `X-Frame-Options`, `Referrer-Policy`, `Content-Security-Policy` | до пилота | Добавить в `default.conf.template` и `nosniff` в API |
| Cookie и хост (`Program.cs`, `HostingSetup.cs:93`, `appsettings.json:3`) | Cookie без `CookieSecurePolicy.Always`; `AllowedHosts: "*"`; `ForwardedHeaders` чистит `KnownProxies` (безопасно только за `nginx`) | после пилота | `CookieSecurePolicy.Always` вне Development; `AllowedHosts` из `Auth:PublicUrl` |
| Стенд (`deploy/docker-compose.yml:52`, `nginx`) | `Database__AutoMigrate: "true"` включено постоянно; `/hangfire` в `nginx` не ограничен по IP (только cookie `admin`, на POST нет антиподделки кроме `SameSite=Lax`) | после пилота | В инструкции стенда закрепить закрытие `/hangfire` по IP или подсети |
| Персональные данные в логах и бэкапах (`AuthSeed.cs:82`, `ConnectModule.cs:63`, `Mail`, `backup.sh`) | `AuthSeed` пишет `Email` в `LogWarning`; SMTP-исключения в логе могут содержать адрес; `ConnectModule` передаёт `Email` в query-строке; `pg_dump` в `backup.sh` не шифруется | до пилота | Убрать `Email` из `AuthSeed`-лога и query-строки (или POST/tempdata); шифрование дампов — регламент/после пилота |

### A3. Ревизия кода: надёжность, данные, зависимости, тесты (01.12.2026)

**Охранный тест и замеры:** `ModelSnapshotGuardTests` (`HasPendingModelChanges` с `UseNpgsql` + `UseSnakeCaseNamingConvention` + `UseOpenIddict`) — пройден, модель совпадает с последней миграцией. Полный прогон всех тестов дважды подряд: 92,3 с и 91,1 с; в обоих прогонах 1470 пройдено, 0 упало (нестабильных нет), 2 пропущено штатно (`[BenchFact]` в `PrintSpeedBench.cs`, что проверяет `JobsSettingsTests`). Сборка: 0 ошибок, 1 предупреждение `xUnit2029` (`TraceabilityTests.cs:52`). Покрытие `RpdFos.Core` сборщиком `coverlet` 10.1.1 (MIT) без миграций: 91,3% строк (79,5% ветвей, 98,2% методов) по всему набору `RpdFos.Api.Tests`; только юнит-тесты без БД (`!Integration`, 1008 тестов) — 51,1% строк (EF-сервисы переходов, аудита и импорта тестируются в Testcontainers; чистая доменная логика: `DocumentTypes` 95,8%, `Printing` 85,8%). Разбор реальных планов и матрицы (`PlanTests`, `Plan2023Tests`, `MatrixTests`, 19 тестов, 46 дисциплин) — 1,25 с при пределе 30 с (`NFR-PER-05`). Зависимости: 0 уязвимых пакетов; устаревший — только `xunit 2.9.3` (Legacy в тестах); все прямые пакеты бесплатные (MIT, Apache-2.0, BSD-2-Clause, PostgreSQL, LGPLv3 у `Hangfire`); `Radzen.Blazor` `[12.1.11]` используется только для `RadzenHtmlEditor` и его диалогов/уведомлений. Смена статуса документов (`DocumentsModule`, `ApprovalsModule`) и публикация шаблона (`TemplateLifecycle.cs:33-55`) атомарны (`NFR-REL-06`).

| Область и место | Что не так | Риск для пилота | Предложение |
|---|---|---|---|
| `ScalarInput.razor:98-101` | `NumberStyles.Number` + `InvariantCulture`: ввод «2,5» читается как `25`; дробь `2.5` принимается для `integer` | до пилота | Нормализовать `,` → `.`, убрать `AllowThousands`, при `integer` не падать в `decimal` |
| Гонки уникальных индексов (`TemplateLifecycle.cs:64`, `EmployeeDirectory.cs:63`, `DepartmentDirectory.cs:43`, `NotificationSettings.cs:74`, `EmailChanges.cs:108`, `UsersModule.cs:51`) | Конфликт при параллельном запросе бросает `DbUpdateException` → 500 вместо 409 | до пилота | Общий обработчик уникальных индексов рядом с `ConcurrencyExceptionHandler` (B1) |
| Отсутствие предвалидации длин и входных значений (`EmployeeDirectory.cs:186`, `DocumentCreation.cs:269`, `DocumentsModule.cs:324`, `TemplatesModule.cs:72,183`, `AuditModule.cs:32`, `FosRules.cs:207`, `HelpPages.cs:25`, `PlanReader.cs:123,475`) | Превышение `HasMaxLength`, пропущенный `JsonElement` (`GetRawText`), даты `0001`/`9999`, `number <= 0` в `task_bank`, `Manual.Load` дают 500 вместо 422/404; `DateOnly.ParseExact` в `PlanReader` без `TryParseExact` | до пилота | Проверить длины строк и `ValueKind`; ограничить `number`/`dates`; `TryParseExact` в `PlanReader` |
| Транзакции вне смены статуса (`EmployeeDirectory.cs:140`, `PrintingModule.cs:43`, `ImportsModule.cs:159`, `DirectoryModule.cs:189`, `UsersModule.cs:166`) | Два `SaveChangesAsync` без транзакции (снятие держателя без преемника) или `SaveChangesAsync` до `Enqueue` | до пилота | Обернуть `ReplaceAsync` и пару `SaveChanges`+`Enqueue` в транзакцию / обработку сбоя |
| Конвертер, почта и Hangfire (`DocumentPrinting.cs:217`, `DirectoryImportJob.cs:14`, `ImportJob.cs:12`, `PdfConverter.cs:83`, `NotificationMailJob.cs:43`, `ReworkReminders.cs:120`) | `DirectoryImportJob` зависает в `running` при рестарте/ошибке; `GeneratedFilesCleanup` без `try/catch` падает на одном файле; у `Gotenberg` не задан предел буфера ответа; нет `[DisableConcurrentExecution]` на `NotificationMailJob` | до пилота | Закрыть `DirectoryImportJob` и `ImportJob` вместе с B1; изолировать удаление в `Cleanup` |
| `audit_log` (`GenerationConfigurations.cs:45-46`, `deploy/docker-compose.yml:51`) | Неизменяемость `NFR-SEC-07` держится только на коде: одна роль БД `rpdfos`; `IpAddress` в сущности не заполняется | после пилота | На остановке решить: триггер/отдельная роль БД до пилота или отступление в гл. 2 |
| Индексы (`NFR-PER-08`: `NotificationsModule.cs:44`, `NotificationMailJob.cs:53`, `ReworkReminders.cs:72`, `AuditJournal.cs:45`, `ImportsModule.cs:187`, `DocumentsModule.cs:82`, `DirectoryModule.cs:34`, `Signatories.cs:69`) | Нет индексов для ленты всех уведомлений `(recipient_id, created_at DESC)`, фоновой рассылки/напоминаний, `audit_log(occurred_at DESC, id DESC)`, `parser_runs(started_at)`, `lower(short_name)`, `(signatory_role, is_active)` | после пилота | Добавить индексы миграцией по приоритету растущих таблиц (`notifications`, `audit_log`) |
| Стенд (`deploy/docker-compose.yml`, `Dockerfile`, `deploy/scripts/backup.sh`) | `proxy` без `condition: service_healthy` (502 на старте); `backup.sh` мешает `restore` опросом раз в 30 с и сбрасывает 26 ч таймер в `loop()`; нет `mem_limit` для `gotenberg`; плавающие теги `postgres:17-alpine`, `dotnet/*:10.0` | до пилота | `service_healthy` для `proxy`, починить гонку/check в `backup.sh`; теги и `mem_limit` — на стенде |
| Клиент без индикатора (`NFR-USA-06`: `Users.razor`, `PrintPanel.razor:51,54`, `DocumentNew.razor:380`, `Documents.razor`, `Templates.razor`, `DirectoryAdmin.razor`, `AuditJournal.razor`, `HistoryPanel.razor`, `ApprovalPanel.razor`, `DeveloperPickerWidget.razor`) | В `Users.razor` нет `busy` вообще; скачивание/предпросмотр PDF, фильтры и поиски в справочнике не блокируют кнопки и не показывают ожидания | до пилота | Добавить `busy` в `Users.razor` и блокировку/текст загрузки при долгих операциях |
| Настройки в коде (`NFR-SUP-06`) и предупреждение сборки | Клиент дублирует лимиты (10 МБ, 2 МБ) и таймауты опроса; в ядре не вынесены пороги ФОС (`FosRegulationThresholds` 20/10/25), `SimilarityThreshold` 0,85, `SmtpMailSender.TimeoutMilliseconds` 30 с, `RequiredLength = 8`; предупреждение `xUnit2029` (`TraceabilityTests.cs:52`) | после пилота | Убрать `xUnit2029` до пилота; вынос порогов ФОС/SMTP — по решению; `Radzen.Blazor` обновлять только с тестом сверки |

**На остановку A3 для решения автора:** 1) состав и разбиение B10 по находкам A2 и A3; 2) 14 требований «нет — решения нет» и «частично» из A1 (в т. ч. `FR-AUTH-05`/`06`, `NFR-SEC-07`, `NFR-SUP-03` 91,3% общим набором vs 51,1% без БД); 3) отступления, не вошедшие в таблицу плана (гл. 2).
