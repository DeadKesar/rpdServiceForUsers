# Трассировка требований

*Этап 8.1, шаг A1 (30.11.2026). Строка на каждое требование FR и NFR раздела «Требования» главы 2 (`docs/design/ВКР_2_Требования.md`) и на каждый сценарий UC-01…UC-10. Статус поставлен по коду и тестам; отступления — по таблице «Отступления реализации от проекта» плана ВКР и итогам журналов этапов. Полноту таблицы проверяет `TraceabilityTests`.*

**Статусы:**
- **сделано** — как в требовании;
- **сделано иначе** — с отступлением, записанным в журнале или таблице отступлений;
- **частично** — часть требования есть, часть нет (чего нет — в последнем столбце);
- **нет — перспектива по решению** — не сделано по решению автора (контур «Перспектива» или отложено);
- **нет — решения нет** — требование MVP не сделано, решения автора нет — вопрос остановки A3;
- **сверх проекта** — требование «Перспектива», сделанное раньше срока;
- **замер — A3** — числовое требование, замер — в шаге A3.

У NFR контур в проекте не указан — считается MVP (кроме оговорённых NFR-LOC-04 и NFR-LOC-05).

## Требования

| № | Контур | Статус | Где сделано | Решение или отступление |
|---|---|---|---|---|
| FR-AUTH-01 | MVP | сделано иначе | OpenIddict в хосте API (`ConnectModule`), код авторизации + PKCE; `AuthTests`, `AuthorizeTests` | OpenIddict внутри хоста API вместо Duende IdentityServer в отдельном контейнере — лицензия (`CLAUDE.md`, таблица отступлений) |
| FR-AUTH-02 | MVP | сделано | Страница входа без регистрации; `UsersModule`, «Учётные записи» (`Users.razor`); `UsersApiTests`, `PasswordLinksTests` | Пароль — временный от администратора или по приглашению (этап 8, A6–A7) |
| FR-AUTH-03 | MVP | сделано | Страницы «Забыли пароль?» и «Новый пароль», `PasswordLinks`; `PasswordLinksTests` | Этап 8, A6. На апробации почты нет: пароли — временные от администратора (этап 8, B6) |
| FR-AUTH-04 | MVP | сделано | Политики `Policies.cs`, `AppRoles`, назначение ролей в `UsersModule`; `UsersApiTests` | Совмещение ролей — этап 6 |
| FR-AUTH-05 | MVP | нет — решения нет | — | Завершения сеанса по бездействию и настройки у администратора нет: токен доступа молча обновляется по cookie входа. Ревизия — A2 |
| FR-AUTH-06 | MVP | нет — решения нет | — | Входы, выходы и неуспешные попытки не журналируются; есть только блокировка Identity после неудачных попыток, `audit_log.ip_address` не заполняется. Найдено в этапе 8 (A11, B11) |
| FR-AUTH-07 | Перспектива | нет — перспектива по решению | — | — |
| FR-AUTH-08 | Перспектива | нет — перспектива по решению | — | Колонка `TwoFactorEnabled` Identity есть, двухфакторного входа нет |
| FR-ADM-01 | MVP | частично | `UsersModule` (создание, роли, отключение и возврат, временный пароль), «Учётные записи»; `UsersApiTests` | Нет удаления учётной записи — уволенного отключают (руководство системного программиста); решения в журнале нет |
| FR-ADM-02 | MVP | сделано | `AuditModule`, «Журнал аудита» (`AuditJournal.razor`), история документа; `AuditJournalApiTests`, `DocumentHistoryApiTests` | Этап 8, A10–A11. Действия с учётными записями, ролями и шаблонами пишутся с шага B8 этапа 8.1 |
| FR-ADM-03 | MVP | нет — решения нет | — | Восстановления из «Удалённый» нет: в итогах этапа 7 — «вне этапа», решения отложить нет |
| FR-ADM-04 | MVP | сделано иначе | `force-status`, `DocumentTransitions.CanForceStatus`, «Редактор»; `DocumentReopeningApiTests` | Администратор — только назад, с комментарием; методист берёт на проверку и возвращает согласованный на исправление (решение 06.11, этап 6; решение 16.11, этап 7, A8) |
| FR-ADM-05 | MVP | нет — решения нет | — | Системных метрик нет. Главная со счётчиками — после этапа 8.1, если останется время (решение 23.11) — это не метрики FR-ADM-05 |
| FR-ADM-06 | MVP | сделано иначе | `DepartmentsModule`, «Кафедры» (`Departments.razor`); `DepartmentsApiTests`, `DepartmentNamesTests` | Только кафедры (название и краткое название); направления, институты и формы обучения — только из файлов (этап 8, B2) |
| FR-ADM-07 | Перспектива | нет — перспектива по решению | — | — |
| FR-ADM-08 | MVP | сделано иначе | `DocumentTypeRegistry`, схемы `*.schema.json` в ядре, снимок схемы в шаблоне; `DocumentTypeSchemaTests`, `TemplatesApiTests` | Структуру типа ведёт разработчик файлами ядра, редактора схемы у администратора нет; методист структуру не меняет (этап 3, B1) |
| FR-USR-01 | MVP | сделано иначе | `ProfileModule` (пароль, смена email), «Профиль»; `EmailChangeTests`, `ProfileApiTests` | Сам пользователь меняет только email (подтверждение по обоим адресам) и пароль; ФИО, кафедра, должность, степень — в справочнике у методиста и администратора (этап 7, A5; решение 23.11, этап 8, A8) — исправить в записке |
| FR-USR-02 | Перспектива | нет — перспектива по решению | — | — |
| FR-SEA-01 | MVP | нет — решения нет | — | Глобального полнотекстового поиска нет (ни `tsvector`, ни поиска по шаблонам, пользователям, компетенциям, комментариям); у «Документов» — только фильтры статуса и плана с учётом роли |
| FR-SEA-02 | MVP | нет — решения нет | — | Сохранённых фильтров нет |
| FR-REP-01 | MVP | нет — решения нет | — | Сводных отчётов (а–г) и выгрузки в `.xlsx`/`.pdf` нет; в итогах этапа 7 — «вне этапа» |
| FR-REP-02 | MVP | нет — решения нет | — | Реестра образовательных программ для аккредитации нет; в итогах этапа 7 — «вне этапа» |
| FR-INT-01 | Перспектива | нет — перспектива по решению | — | — |
| FR-INT-02 | Перспектива | нет — перспектива по решению | — | — |
| FR-INT-03 | Перспектива | нет — перспектива по решению | — | — |
| FR-HLP-01 | MVP | нет — перспектива по решению | — | Мастер первого документа — перспектива (решение 23.11, этап 8; ПМИ — «нет в Системе») |
| FR-HLP-02 | MVP | сделано | Кнопка «?» в шапке, `HelpModule`, страницы `/help`; `HelpTests`, `ManualsTests` | «?» открывает раздел руководства для страницы и роли (этап 8, B12) |
| FR-TPL-01 | MVP | сделано | `TemplatesModule`, «Шаблоны», «Шаблон»; `TemplatesApiTests` | — |
| FR-TPL-02 | MVP | сделано иначе | `ImportsModule` + `ImportJob` (Hangfire), «Импорт» (ход, сводка, замечания с файлом, листом и строкой); `ImportsApiTests`, `ImportTests` | Файл должностей — не в комплекте импорта, его загружает администратор в справочнике (решение 31.10, этап 5.2). Ход — опросом статуса задачи, без SignalR (таблица отступлений) |
| FR-TPL-03 | MVP | сделано | `DisciplineDataExtractor` (`PlanReader`), `ReferenceImporter`; `PlanTests`, `Plan2023Tests` | — |
| FR-TPL-04 | MVP | сделано | `CompetenceListReader`, `ReferenceImporter`; `CompetenceTests` | — |
| FR-TPL-05 | MVP | сделано | `CompetenceMatrixReader`, `MatrixResolver`; `MatrixTests`, `MatrixSimilarityTests` | Матрица хранится на уровне компетенций |
| FR-TPL-06 | MVP | сделано | `ReferenceImporter.AddMatrix`, `MatrixResolver` (неизвестный код — замечание); `ImportTests` | — |
| FR-TPL-07 | MVP | сделано иначе | Строки матрицы (`MatrixRowsPanel.razor`), исправление полей плана в документе; `MatrixRowsApiTests`, `PlanCorrectionApiTests` | Поля плана исправляют методист и администратор в документе с историей в `audit_log` (этап 5.1); строки матрицы без пары привязываются вручную (этап 5.2; этап 7.1, шаг 1) |
| FR-TPL-08 | MVP | сделано | `TemplateStatuses`, `TemplateTransitions`; документ — только по опубликованному; `TemplateTransitionsTests`, `TemplatesApiTests` | — |
| FR-TPL-09 | MVP | сделано | `TemplateLifecycle` (редакции, прежняя — «Архивный»); `TemplatesApiTests` | — |
| FR-TPL-10 | MVP (архитектура) / Перспектива (реализация) | частично | `DocumentTypeRegistry` + файлы типа (схема, закладки, лист согласования), формы по схеме; `DocumentTypeSchemaTests`, `SchemaBundleTests` | РПД и ФОС есть. Новый тип без правки ядра не добавить: список типов — в конструкторе реестра, в ядре и клиенте есть ветвления по РПД/ФОС; решения нет |
| FR-TPL-11 | MVP | частично | `TemplateCheck` (план, файл оформления, закладки и их цели, лист согласования); `TemplateCheckTests` | Полноты обязательных полей и сумм часов при публикации шаблона нет — они проверяются у документа (FR-VAL-01); решения нет |
| FR-TPL-12 | MVP | сделано иначе | `DirectoryModule`, `DirectoryImportJob`, «Справочник сотрудников»; `DirectoryAdminApiTests`, `EmployeesTests` | Справочник ведётся на странице, файл должностей — начальная загрузка у администратора (решение 31.10, этап 5.2) |
| FR-TPL-13 | MVP | сделано | `PrintMapping`, `DocxBookmarks`, `PrintMappingValidator`; `TemplateCheckTests`, `DocxBookmarksTests` | Сопоставление — по умолчанию из реестра типа, правки в интерфейсе нет |
| FR-TPL-14 | MVP | сделано иначе | `DocumentMetadata` (`x-visible-if`), печать «…не предусмотрено»; `DocumentSubmissionTests` | Состав разделов — по данным документа (исправимы методистом), а не плана (решение 31.10, этап 5.2) |
| FR-DOC-01 | MVP | сделано | «Создание документа» (`DocumentNew.razor`), `DocumentsModule`; `DocumentsApiTests`, `FosCreationApiTests` | — |
| FR-DOC-02 | MVP | сделано | `DocumentCreation`, `DocumentPrefill` (`x-source`); `DocumentsApiTests` | — |
| FR-DOC-03 | MVP | сделано | «Редактор» (`DocumentEditor.razor`: круги заполненности разделов), `DocumentMetadata`; `DocumentSubmissionTests` | — |
| FR-DOC-04 | MVP | частично | `SchemaField`, `SchemaContext` — рамка и подпись «Обязательное поле»; `DocumentEditingApiTests` | Выделяются незаполненные обязательные поля по результату проверки; постоянной пометки обязательного поля нет; решения нет |
| FR-DOC-05 | MVP | сделано | «Редактор»: автосохранение раз в 4 мин и при уходе из раздела, «Сохранено в ЧЧ:ММ»; `DocumentEditingApiTests` | — |
| FR-DOC-06 | MVP | частично | «Сохранить», «Сохранить и выйти», «Отправить на проверку»; `DocumentReviewApiTests` | Полноту проверяет сервер, но модального подтверждения перед отправкой нет; решения нет |
| FR-DOC-07 | MVP | сделано иначе | `DocumentBasing`, «Создать на основе»; `DocumentBasedOnApiTests`, `DocumentBasingTests` | Основа — и документы закреплённых дисциплин, у методиста и администратора — любые (решение 16.11, этап 7, A11) |
| FR-DOC-08 | MVP | сделано иначе | `DocumentAccess` (`DocumentViewer`); `DocumentEditingApiTests`, `DisciplineAccessApiTests` | Читают ещё закреплённые за дисциплиной и авторы связанных РПД/ФОС; правит один автор (решение 16.11, этап 7, A10; этап 8, A4) |
| FR-DOC-09 | MVP | частично | `HistoryModule`, `DocumentTimeline`, «История» (`HistoryPanel.razor`), снимки `document_versions`; `DocumentHistoryApiTests` | Есть кто и когда менял статус и поля плана. Нет: какие поля правил автор, просмотра сохранённых версий (снимки пишутся, экрана нет); решения нет |
| FR-DOC-10 | MVP | частично | «Печать» (`PrintPanel.razor`): точный режим — PDF тем же генератором; `PrintingTests` | Черновой режим — его роль выполняет редактор (этап 5, B7). Предпросмотра шаблона с тестовыми данными нет; решения нет |
| FR-DOC-11 | MVP | сделано | `DocumentStatuses` (9 статусов); `DocumentTransitionsTests`, `DocumentArchiveApiTests` | — |
| FR-DOC-12 | MVP | сделано иначе | `TemplateLifecycle.PublishAsync`, `DocumentApproval.OutdateBaseAsync`; `DocumentOutdatedTests` | «Устарел» ставит и согласование преемника «на основе» (решение 16.11, этап 7, A11) |
| FR-DOC-13 | MVP | нет — решения нет | — | Сравнения версий нет; в итогах этапа 7 — «вне этапа», решения перевести в перспективу нет |
| FR-DOC-14 | MVP | сделано | Составители в листе согласования (упорядоченный список); правит один автор; `DocumentsApiTests` | — |
| FR-DOC-15 | MVP | сделано | Передача документа (методист, администратор); `DocumentTransferApiTests` | — |
| FR-DOC-16 | Перспектива | нет — перспектива по решению | — | — |
| FR-DOC-17 | Перспектива | нет — перспектива по решению | — | — |
| FR-DOC-18 | MVP | сделано | `DocumentCreation` (элективные и факультативные — да; модули, практики, ГИА — нет); `DocumentsApiTests` | — |
| FR-DOC-19 | MVP | сделано иначе | `FosSnapshot`, «Обновить из РПД»; `FosCreationApiTests`, `FosSnapshotTests` | Наследуемое — снимок `linked_rpd` с пометкой «РПД изменилась» (этап 7, B3; таблица отступлений) |
| FR-DOC-20 | MVP | сделано | Radzen HtmlEditor + `RichTextSanitizer`, печать в DOCX; `RichTextSanitizerTests`, `RichTextTablePrintingTests` | Bootstrap + Radzen HtmlEditor вместо MudBlazor (этап 4) |
| FR-DOC-21 | Перспектива | сверх проекта | `ImagesModule`, рисунки PNG и JPEG в тексте и в печати; `DocumentImagesApiTests`, `RichTextImagePrintingTests` | Сделаны рисунки; редактор формул — перспектива (решение 21.11, этап 7, B1, B4а) |
| FR-DOC-22 | MVP | сделано иначе | Банк заданий и билеты в схеме ФОС, «Перенумеровать»; `FosBankTests` | Группа банка — вид, раздел, семестры, форма контроля; ссылка паспорта — диапазон (этап 7, B2, B5) |
| FR-DOC-23 | Перспектива | нет — перспектива по решению | — | — |
| FR-REV-01 | MVP | частично | «Проверка» (`Review.razor`), фильтры статуса и плана в «Документах»; `DocumentApprovalApiTests` | Нет фильтров по автору, дисциплине и дате отправки; «На доработке» и «На согласовании» — только фильтром «Документов»; решения нет |
| FR-REV-02 | MVP | сделано | Замечания к полям (`CommentPlaces`, `FieldComments`); `DocumentReviewApiTests`, `CommentPlacesApiTests` | Замечания к полям оставляет и согласующий (этап 7, A2) |
| FR-REV-03 | MVP | сделано | `DocumentReview.ReturnAsync`, «Вернуть автору» неактивна без замечаний; `DocumentReviewApiTests` | — |
| FR-REV-04 | MVP | сделано иначе | `DocumentReview.AcceptAsync` → `DocumentApproval.BeginAsync`; `DocumentApprovalApiTests` | PDF при приёме не формируется (этап 6, B2); приём — ещё и без ошибок полной проверки (решение 31.10, этап 5.2) |
| FR-REV-05 | MVP | сделано | `ApprovalsModule`, «Согласование» (`Approvals.razor`); `DocumentApprovalApiTests` | Второй список «Отмеченные мной» (решение 15.11, этап 6.1, C4) |
| FR-REV-06 | MVP | сделано | `DocumentApproval` (отметка, возврат с обязательным комментарием); `DocumentApprovalApiTests` | — |
| FR-REV-07 | MVP | сделано | `document_status_history`, `audit_log`, «История», «Журнал аудита»; `DocumentHistoryApiTests`, `AuditJournalApiTests` | — |
| FR-REV-08 | MVP | сделано иначе | `NotificationsModule`, настройки каналов и частоты в профиле, `NotificationMailJob`; `NotificationPreferencesTests`, `NotificationDigestTests` | События «новый комментарий» нет — число замечаний в уведомлении о возврате; дедлайн — срок доработки (этап 6.1, C3; этап 7, A3–A6); час дайджеста общий (этап 8, A8) |
| FR-REV-09 | Перспектива | сверх проекта | `ReworkReminders`, расписание `JobSchedule`; `ReworkReminderTests` | Срок — сутками по 24 ч; ссылка заведующему — если документ ему открыт (решение 16.11, этап 7, A6) |
| FR-REV-10 | Перспектива | нет — перспектива по решению | — | Документ не закреплён за одним методистом: любой видит и комментирует; совместного просмотра нет |
| FR-REV-11 | MVP | сделано | Правка методистом на проверке со снимком в истории; `DocumentReviewApiTests` | После приёма методист и администратор правят поля плана с историей (этап 5.1) |
| FR-REV-12 | MVP | сделано | `Signatories` (правила подписантов), лист согласования шаблона; `SignatoryResolutionTests`, `SignatoryRulesTests` | Лист хранит только ввод автора (этап 4); председатель УМК — по направлению, `users.direction_id` (этап 6.1, C6) |
| FR-REV-13 | MVP | сделано иначе | Назначение места (`ApprovalsModule`, `DocumentApproval.AssignAsync`); `DocumentApprovalApiTests` | Назначение действует в электронном круге и не меняет печатный лист (решение 15.11, этап 6.1) |
| FR-REV-14 | MVP | сделано | Отметка в `document_signatures`, «Согласование»; `DocumentApprovalApiTests` | — |
| FR-REV-15 | Перспектива | нет — перспектива по решению | — | — |
| FR-GEN-01 | MVP | сделано | `DocxGenerator`, `DocumentPrinting`, `FosPrint` (Open XML SDK); `DocxGenerationTests`, `PrintingTests` | Файл оформления РПД v5 — 80 закладок, ФОС — 52 (этапы 5.1, 7, 7.1, 8) |
| FR-GEN-02 | MVP | сделано | PDF из сформированного DOCX (`GotenbergPdfConverter`); `DocxGenerationTests`, `GotenbergPdfConverterTests` | Конвертер — Gotenberg (этап 5) |
| FR-GEN-03 | MVP | сделано иначе | Имя файла в `DocumentPrinting`; `PrintingTests`, `FosPrintingTests` | С учебным годом: `РПД_<дисциплина>_<ГГГГ-ГГГГ>` (этап 5.2) |
| FR-GEN-04 | MVP | сделано иначе | `PrintingModule`, очередь Hangfire `generation`, «Печать»; `NotificationsApiTests` | Прогресс — статус задачи опросом, без SignalR (таблица отступлений); уведомление по готовности (этап 7, A3) |
| FR-GEN-05 | MVP | нет — перспектива по решению | — | Пакетное формирование — перспектива по заданию этапа 5 («вне этапа»); в журнале не записано |
| FR-GEN-06 | MVP | сделано | `GeneratedFilesCleanup` (ежедневно), `Generation:RetentionDays` = 30; `DocxGenerationTests` | — |
| FR-GEN-07 | Перспектива | нет — перспектива по решению | — | — |
| FR-GEN-08 | MVP | нет — решения нет | — | Пакетной отправки на проверку нет — отправка по одному документу |
| FR-GEN-09 | Перспектива | нет — перспектива по решению | — | — |
| FR-VAL-01 | MVP | сделано | Правило `topic_hours_match_total` (ошибка), суммы при вводе в тематическом плане; `ValidationRulesTests`, `DocumentValidatorTests` | Сверка по каждому виду занятий и семестру (этап 5, B2) |
| FR-VAL-02 | MVP | сделано | Правило `unique_competence_codes`; `ValidationRulesTests` | — |
| FR-VAL-03 | MVP | сделано | Правило `competences_match_matrix`; `ValidationRulesTests` | Матрица — на уровне компетенций: у каждой компетенции матрицы — хотя бы один индикатор (этап 5, B2) |
| FR-VAL-04 | MVP | сделано иначе | Правило `all_indicators_have_means`, сквозная проверка РПД ↔ ФОС; `FosRulesTests` | Предупреждение, отправку не блокирует (решение 16.11, этап 7, B8) |
| FR-VAL-05 | MVP | сделано | `DisciplineDataExtractor`, замечания с файлом, листом и строкой; `RobustnessTests`, `ImportTests` | Колонка — в тексте замечания |
| FR-VAL-06 | Перспектива | нет — перспектива по решению | — | — |
| FR-VAL-07 | MVP | сделано иначе | Правила `all_indicators_have_means`, `scale_matches_control_type`, статус РПД; `FosRulesTests` | Блокирует только статус РПД, остальное — предупреждения (решение 16.11, этап 7, B8) |
| FR-VAL-08 | MVP | сделано иначе | `FosMeansRecommender`, `fos.means-suggestions.json`, «Предложить»; `FosMeansRecommenderTests` | В документе ФОС по формам контроля и видам занятий РПД; справочник «компетенция — средство» — идея (решение 16.11, этап 7, B6) |
| FR-VAL-09 | MVP | сделано иначе | Правило `fos_passport_consistent`; `FosRulesTests` | Предупреждение (решение 16.11, этап 7, B8) |
| FR-VAL-10 | MVP | сделано иначе | Правило `control_forms_match`; `FosRulesTests` | Предупреждение; формы сравниваются нестрого, без справочника форм (решение 16.11, этап 7, B8) |
| NFR-USA-01 | MVP | частично | Вёрстка Bootstrap; проверки в браузере и снимки руководств — Edge; ПМИ — Chrome и Edge | Firefox и Яндекс Браузер не проверялись (этап 8, B9), версии не сверялись |
| NFR-USA-02 | MVP | частично | Bootstrap, перелом на 641 px (`MainLayout.razor.css`, `NavMenu.razor.css`) | На 1366×768 и 4K не проверялось (рабочие места ПМИ — 1920×1080); решения нет |
| NFR-USA-03 | MVP | частично | Меню по роли (`NavMenu.razor`), «С чего начать» на главной | Dashboard роли нет — главная со счётчиками после этапа 8.1 (решение 23.11); число кликов не проверялось |
| NFR-USA-04 | MVP | сделано | Русские подписи страниц, заголовки ошибок `ProblemTitles`; `ProblemDetailsTests` | Технические имена в отчёте о формировании — шаг B9 этапа 8.1; панель Hangfire — на английском, только у администратора |
| NFR-USA-05 | MVP | сделано | `title` у нестандартных элементов (`MoveButtons`, виджеты форм, «?», колокольчик) | — |
| NFR-USA-06 | MVP | частично | Спиннеры на «Импорте», «Печати», «Справочнике сотрудников»; «Загрузка…», «Сохранение…» | Прочие действия только блокируют кнопку; прогресс — опросом статуса, без SignalR (таблица отступлений) |
| NFR-USA-07 | MVP | сделано | `ProblemTitles` (описание и шаги), замечания импорта с файлом, листом и строкой; общий `AppErrorBoundary` и `ApiErrorClassifier` (обрыв связи, 5xx, 404, 401/403); подписи полей в отчёте о формировании и уточнённые отказы при импорте, сохранении и приёме; `ApiErrorClassifierTests`, `PrintPanelTests`, `ImportsApiTests`, `DocumentReviewApiTests` | Этап 8.1, шаги B2 и B9 |
| NFR-USA-08 | MVP | нет — перспектива по решению | «С чего начать» на главной, руководства | Мастер первого входа (FR-HLP-01) — перспектива (решение 23.11, этап 8); 30 минут освоения — на апробации |
| NFR-USA-09 | MVP | сделано | Кнопка «?» (`HelpButton`, `HelpMap`), страницы `/help`; `HelpTests` | Справка открыта без входа (этап 8, B12) |
| NFR-USA-10 | MVP | частично | `aria-label`, `role` в меню, колокольчике, диалоге подтверждения | Контраст, клавиатура и семантика по WCAG 2.1 AA не проверялись; решения нет |
| NFR-REL-01 | MVP | замер — A3 | `restart: unless-stopped`, проверки здоровья служб в `deploy/docker-compose.yml`; `StandFilesTests` | Доступность измерима только на апробации; мониторинга нет; стенд — компьютер кафедры (решение 23.11, этап 8) |
| NFR-REL-02 | MVP | сделано | Автосохранение раз в 4 мин (`DocumentEditor.razor`); `DocumentEditingApiTests` | Интервал постоянный — в пределах FR-DOC-05 (этап 8.1) |
| NFR-REL-03 | MVP | сделано | `DisciplineDataExtractor`: испорченный файл — замечание, разбор не падает; `RobustnessTests`, `ImportTests` | — |
| NFR-REL-04 | MVP | сделано | Версия документа — маркер конкуренции, `ConcurrencyExceptionHandler` (409), плашка конфликта в редакторе; `DocumentEditingApiTests` | — |
| NFR-REL-05 | MVP | сделано иначе | Служба `backup` (`deploy/scripts/backup.sh`, ночью, 30 копий); `StandFilesTests` | Копии делает служба compose, а не планировщик ОС (этап 8, B7) |
| NFR-REL-06 | MVP | сделано | Смена статуса, история, аудит и уведомления — одним `SaveChangesAsync` (`DocumentReview`, `DocumentApproval`) | Теста отката нет — ревизия A3 |
| NFR-REL-07 | MVP | нет — решения нет | Все задачи Hangfire — без повторов (`AutomaticRetry` = 0) | Импорт без повторов — решение этапа 2, в таблице отступлений нет (правка главы 2); повторы печати при недоступном конвертере — шаг B1 этапа 8.1 |
| NFR-REL-08 | MVP | замер — A3 | Автосохранение 4 мин; `DocumentSaveSession` сохраняет ввод при обрыве и 5xx до возврата связи; `DocumentSaveSessionTests` | Вероятность потери замеряется при эксплуатации (вне этапа 8.1); логика сохранения проверена в шаге B2 этапа 8.1 |
| NFR-PER-01 | MVP | замер — A3 | — | Замера нет; нагрузочные замеры — вне этапа 8.1 (задание) |
| NFR-PER-02 | MVP | замер — A3 | — | Замера первой отрисовки нет; вне этапа 8.1 (задание) |
| NFR-PER-03 | MVP | сделано | `Bench/PrintSpeedBench`: худшее время DOCX 1,9 с, PDF 1,7 с (5 пользователей) | Предварительно, на компьютере автора (этап 8, B3); окончательно — И9 ПМИ на стенде |
| NFR-PER-04 | MVP | нет — перспектива по решению | — | Пакетной генерации (FR-GEN-05) нет — мерить нечего |
| NFR-PER-05 | MVP | замер — A3 | Разбор `DisciplineDataExtractor`, очередь `parsing` | Время разбора плана из 50 дисциплин не замерялось (план фикстуры — 46) |
| NFR-PER-06 | MVP | замер — A3 | `PrintSpeedBench` — только печать, до 5 пользователей | 50 пользователей не замерялись; вне этапа 8.1 (задание) |
| NFR-PER-07 | MVP | замер — A3 | Разбор без пределов числа строк; `PlanTests` (46 дисциплин), `MatrixTests` | План на 100 дисциплин и матрица на 100 компетенций не проверялись |
| NFR-PER-08 | MVP | сделано | Индексы документов (автор и статус, статус и дата, шаблон, дисциплина), шаблонов (тип и статус), планов | Индекса полнотекстового поиска нет — нет FR-SEA-01; частота запросов — ревизия A3 |
| NFR-PER-09 | MVP | нет — решения нет | — | Нет полнотекстового поиска (FR-SEA-01) |
| NFR-SUP-01 | MVP | сделано иначе | 17 модулей Carter `Features/<Область>`; правила домена — в `RpdFos.Core` | Проекты Core / Api / Web вместо Api / Domain / Infrastructure / BlazorClient / Shared (`CLAUDE.md`, таблица отступлений) |
| NFR-SUP-02 | MVP | частично | OpenAPI и Swagger UI (`Program.cs`); `HostingSetupTests` | Только в Development (этап 8, B4); описаний, примеров и ответов-ошибок нет — только теги |
| NFR-SUP-03 | MVP | сделано | Юнит- и интеграционные тесты `tests/RpdFos.Api.Tests` (`Documents`, `DocumentTypes`, `Printing`, `Integration`); `coverlet` 10.1.1 | Без автогенерированных миграций: 91,3% строк (79,5% ветвей, 98,2% методов) всем набором; только юнит-тесты без БД — 51,1% (EF-сервисы переходов, аудита и импорта проверяются в Testcontainers) |
| NFR-SUP-04 | MVP | сделано | Интеграционные тесты на PostgreSQL в Testcontainers: `FosCycleApiTests`, `DocumentApprovalApiTests`, `DocxGenerationTests` | Сценарий покрыт по участкам, одного сквозного теста нет |
| NFR-SUP-05 | MVP | нет — решения нет | Встроенный `ILogger` (консоль), журналы контейнеров | Serilog и отдельного приёмника критических событий нет; в задании этапа 8 — «вне этапа» |
| NFR-SUP-06 | MVP | частично | `appsettings*.json`, переменные окружения, `deploy/.env.example`; проверка настроек `RpdFos.Manuals -- --check`, `StandFilesTests` | Часть пределов — константы: 10 МБ в клиенте, 2 МБ на рисунок; срок токена — в коде (шаг B7 этапа 8.1); ревизия — A3 |
| NFR-SUP-07 | MVP | нет — решения нет | — | CI нет, образ собирается вручную (`Dockerfile`); в задании этапа 8 — «вне этапа» |
| NFR-SUP-08 | MVP | сделано | Руководство системного программиста (`docs/manuals/sysadmin.md` → PDF); `ManualsTests` | 36 страниц (этап 8, B11) |
| NFR-SUP-09 | MVP | сделано | Руководства преподавателя и методиста → PDF, справка `/help`; `HelpTests`, `ManualsTests` | — |
| NFR-SUP-10 | MVP | частично | `DocumentTypeRegistry` + файлы типа (схема, закладки, лист согласования), формы по схеме | Интерфейсов `IDocumentType`, `ITemplateParser`, `IDocumentGenerator` нет; типы РПД и ФОС и их правила — в коде; решения нет |
| NFR-SEC-01 | MVP | сделано | nginx стенда: TLS 1.2 и 1.3, 80 → 443; `StandFilesTests` | — |
| NFR-SEC-02 | MVP | сделано | ASP.NET Core Identity (PBKDF2); `PasswordLinksTests`, `TemporaryPasswordTests` | — |
| NFR-SEC-03 | MVP | сделано | EF Core без сырого SQL, Blazor, `MarkupString` — только для очищенного текста, bearer-токены | Ревизия — A2 |
| NFR-SEC-04 | MVP | сделано | `DocumentValidator` (JSON Schema и правила) → 422; `DocumentValidatorTests`, `DocumentEditingApiTests` | — |
| NFR-SEC-05 | MVP | частично | Расширение и размер — импорт, шаблон, справочник; разбор DOCX; сигнатура PNG и JPEG (`ImageFiles`); `DocumentImagesApiTests` | Нет проверки MIME и антивируса; пределы — 10 МБ, а не 20 (идея этапа 8, B5 — ревизия A2) |
| NFR-SEC-06 | MVP | сделано иначе | `DocumentAccess`, `DocumentVisibility`; `DisciplineAccessApiTests` | Читать дают ещё закрепление дисциплины и связь РПД ↔ ФОС (FR-DOC-08; этап 7, A10; этап 8, A4) |
| NFR-SEC-07 | MVP | частично | `audit_log` (`AuditEvents`) и `document_status_history`; `AuditJournalApiTests` | Неизменяемость в базе не закреплена (ни триггера, ни отзыва прав) — ревизия A3 |
| NFR-SEC-08 | MVP | частично | Локальное хранение, разграничение доступа, хеши паролей, журнал nginx без строки запроса (этап 8, B5) | Оценки соответствия 152-ФЗ и регламентам нет — ревизия A2 |
| NFR-SEC-09 | MVP | сделано | Внутренняя сеть compose, конвертер локально; `StandFilesTests` | — |
| NFR-SEC-10 | MVP | сделано | `RichTextSanitizer` (HtmlSanitizer, белый список); `RichTextSanitizerTests`, `RichTextImageSanitizerTests` | Белый список расширен таблицами и рисунками (этап 7, B4а) |
| NFR-SCA-01 | MVP | сделано | Контекст — в токене и БД; ключи Data Protection на томе (`HostingSetup`); `HostingSetupTests` | Файлы печати — на томе экземпляра |
| NFR-SCA-02 | MVP | частично | nginx перед хостом, хост без состояния | В compose один хост; несколько экземпляров не проверялись, нужен общий том файлов |
| NFR-SCA-03 | MVP | сделано | Hangfire на PostgreSQL, очереди `parsing`, `generation`, `mail`; `JobsTests`, `JobsSettingsTests` | — |
| NFR-SCA-04 | MVP | частично | `DocumentTypeRegistry` + файлы типа, формы по схеме (`WidgetRegistry`) | Новый тип требует правки кода (см. FR-TPL-10, NFR-SUP-10) |
| NFR-SCA-05 | MVP | частично | REST API модулей Carter, OpenAPI в Development | Форматов обмена для FR-INT-01…03 нет (перспектива) |
| NFR-LOC-01 | MVP | сделано | `RussianIdentityErrorDescriber`, `ProblemTitles`, тексты клиента и уведомлений; `ProblemDetailsTests` | — |
| NFR-LOC-02 | MVP | сделано | Подписи схем РПД и ФОС по Положениям СТАНКИН, статусы по-русски | — |
| NFR-LOC-03 | MVP | частично | Даты `дд.мм.гггг`; `NotificationDigestTests` | Числа в клиенте — в инвариантной культуре: точка, без разделителя разрядов |
| NFR-LOC-04 | MVP / Перспектива (другие вузы) | сделано | Файлы оформления DOCX СТАНКИН с закладками, `DocxGenerator`; `DocxGenerationTests` | Другой вуз может загрузить свой файл оформления в пределах схем СТАНКИН |
| NFR-LOC-05 | Перспектива | нет — перспектива по решению | — | — |

## Сценарии использования

| Сценарий | Название | Где реализован | Чем отличается от проекта |
|---|---|---|---|
| UC-01 | Импорт исходных данных и создание шаблона | «Импорт» (`Imports.razor`) + `ImportsModule` → `ImportJob` (Hangfire, очередь parsing); «Шаблон» (`Template.razor`) + `TemplatesModule`; `ImportsApiTests`, `ImportTests` | Импорт — отдельно от шаблона: шаблон берёт уже загруженный план (этапы 2–3). Файлов три, должности ведёт администратор (этап 5.2). Строки матрицы без пары методист привязывает вручную (этапы 5.2, 7.1). Статусы шаблона: пустой → черновик (после файла оформления) → сохранённый черновик |
| UC-02 | Публикация шаблона | «Шаблон» — «Опубликовать»; `TemplatesModule` (`publish`, `revisions`) → `TemplateLifecycle`, `TemplateCheck`; `TemplatesApiTests`, `DocumentOutdatedTests` | Проверка перед публикацией — план, файл оформления, сопоставление закладок, лист согласования; суммы часов сверяются в документе, а не в шаблоне (этап 3). «Устарел» ставит и согласование преемника (этап 7, A11) |
| UC-03 | Создание РПД по шаблону | «Создание документа» (`DocumentNew.razor`); `DocumentsModule` → `DocumentCreation`, `DocumentPrefill`, `DocumentBasing`; `DocumentsApiTests`, `DocumentBasedOnApiTests` | Выбирается опубликованный шаблон плана и дисциплина. На дисциплину — один незавершённый документ. Основа «на основе» — свои документы и закреплённых дисциплин, у методиста и администратора — любые (этап 7, A11). 2а — подписанта назначают перед запуском согласования |
| UC-04 | Редактирование с автосохранением | «Редактор» (`DocumentEditor.razor`): автосохранение раз в 4 мин и при уходе из раздела; `DocumentsModule` (`sections`, `save`); `DocumentEditingApiTests` | На доработке правка и «Сохранить» статус не меняют — документ остаётся «На доработке» (этап 5). Поля плана закрыты только для автора (этап 5.1) |
| UC-05 | Отправка на проверку | «Редактор» — «Отправить на проверку»; `DocumentsModule` (`submit`) → `DocumentSubmission`, `DocumentValidator`; `DocumentReviewApiTests` | Пакетной отправки (1а, FR-GEN-08) нет — решения нет. Правила ФОС и РПД ↔ ФОС: блокирует только статус РПД, остальные — предупреждения (этап 7, B8) |
| UC-06 | Проверка и возврат на доработку | «Проверка» (`Review.razor`), «Редактор» — «Взять на проверку», «Вернуть», замечания к полям; `DocumentsModule` (`comments`, `return`, `take`) → `DocumentReview`; `DocumentReviewApiTests` | В очереди «Проверка» нет фильтров по автору, дисциплине и дате — решения нет (фильтры статуса и плана — в «Документах»). Методист берёт на проверку из статусов автора с причиной (этап 6, A1; этап 7, A8) |
| UC-07 | Приём документа | «Редактор» — «Принять»; «Согласование» (`ApprovalPanel.razor`) — «Назначить», «Запустить согласование»; `DocumentReview.AcceptAsync` → `DocumentApproval.BeginAsync`; `DocumentApprovalApiTests` | Предварительный PDF при приёме не формируется (этап 6, B2). Приём — ещё и без ошибок полной проверки (этап 5.2). 3а: документ остаётся «Принят», пока место не назначено и согласование не запущено (этап 6, B2). Без электронных мест — сразу «Согласован» |
| UC-08 | Параллельное электронное согласование | «Согласование» (`Approvals.razor`: очередь и «Отмеченные мной»), «Редактор» — «Согласовать»; `ApprovalsModule` → `DocumentApproval.ApproveAsync`; `DocumentApprovalApiTests`, `FosCycleApiTests` | Переход в «Согласован» после последней отметки — автоматический. Добавлено: список «Отмеченные мной» (этап 6.1, C4); замечания согласующего к полям, «Согласовать» при своих неснятых замечаниях запрещено (этап 7, A2) |
| UC-09 | Возврат с согласования | «Редактор» — «Вернуть на проверку» с обязательным комментарием; `ApprovalsModule` (`reject`) → `DocumentApproval.RejectAsync`; `DocumentApprovalApiTests` | Как в проекте: документ — методисту «На проверке». Добавлено: пометка «с согласования» в очереди проверки (этап 6.1, C4), остальным согласующим — «круг прерван» (этап 8, A1) |
| UC-10 | Генерация DOCX/PDF | «Печать» (`PrintPanel.razor`); `PrintingModule` → `DocumentPrinting` (Hangfire, очередь generation); `DocxGenerationTests`, `NotificationsApiTests` | Пакетной генерации (1а) нет. Уведомление о готовности (этап 7, A3). Имя файла — с учебным годом (этап 5.2). PDF — Gotenberg (этап 5). Автор печатает в любом статусе, методист — с проверки (этап 6, B2–B3) |
