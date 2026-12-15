# Dokumentlagring – Supabase Storage

Knowledge-dokument (PDF, DOCX, TXT) lagras i en **privat** bucket i Supabase Storage.
Webbläsaren pratar aldrig direkt med Storage – allt går via API:t:

```
Webbläsare ──(JWT)──▶ Nodia API ──(sb_secret_ i "apikey")──▶ Supabase Storage
                       │
                       ├─ verifierar JWT och medlemskap i företaget
                       ├─ validerar filtyp, innehåll och storlek
                       └─ läser/skriver bara {companyId}/{knowledgeBaseId}/{documentId}
```

## Säkerhetsprinciper

- Bucketen är **privat** (`public = false`) och har **inga Storage-policies** för
  `anon`/`authenticated`. Utan policy nekar Supabase all åtkomst med användar-JWT eller
  publishable key – filerna kan bara nås med server-nyckeln.
- Server-nyckeln (`sb_secret_…`) finns **bara** i backendens user-secrets / miljövariabler.
  Aldrig i `appsettings*.json`, Git, loggar eller frontend. Ett test
  (`StorageSecurityTests`) spärrar nyckeln i incheckade konfigurationsfiler.
- Objektnyckeln byggs bara av id:n (`KnowledgeDocument.BuildStoragePath`). Användarens
  filnamn används aldrig i sökvägen, och sökvägen skickas aldrig till klienten.
- HttpClient-loggningen är avstängd för Storage-klienten (`RemoveAllLoggers`), så varken
  sökvägar eller headers loggas. Fel loggas som `DocumentStorageException` med bara
  operation och HTTP-status.
- Integrationstesterna använder `InMemoryDocumentStorage` och når aldrig Supabase.

## Engångsuppsättning (kräver godkännande – körs inte automatiskt)

Bucketen skapas inte av EF-migrationen: Storage-schemat finns bara i Supabase, inte i
testdatabasen. Kör följande en gång i Supabase SQL Editor (eller via Supabase MCP).

### 1. Skapa bucketen

```sql
insert into storage.buckets (id, name, public, file_size_limit, allowed_mime_types)
values (
    'knowledge-documents',
    'knowledge-documents',
    false,                       -- privat
    26214400,                    -- 25 MB, samma gräns som API:t
    array[
        'application/pdf',
        'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
        'text/plain'
    ]
)
on conflict (id) do update set
    public             = false,
    file_size_limit    = excluded.file_size_limit,
    allowed_mime_types = excluded.allowed_mime_types;
```

`file_size_limit` och `allowed_mime_types` är ett extra skydd – API:t validerar redan
storlek och verkligt filinnehåll innan något laddas upp.

### 2. Kontrollera att bucketen är privat och att inga policies öppnar den

```sql
-- Ska ge exakt en rad med public = false.
select id, public, file_size_limit, allowed_mime_types
from storage.buckets
where id = 'knowledge-documents';

-- Alla policies på storage.objects. Granska särskilt policies som
--   a) nämner 'knowledge-documents', eller
--   b) INTE filtrerar på bucket_id alls (de gäller då ALLA buckets).
-- För Knowledge ska inga policies ge anon/authenticated åtkomst.
select policyname, roles, cmd, qual, with_check
from pg_policies
where schemaname = 'storage' and tablename = 'objects';
```

### 3. Lägg in server-nyckeln i backendens user-secrets

Skapa en **secret key** i Supabase Dashboard → Project Settings → API Keys
(ge den ett namn, t.ex. `nodia-api`). Lägg sedan in den lokalt:

```powershell
cd NodiaApi
dotnet user-secrets set "Supabase:SecretKey" "sb_secret_..."
```

Docker Compose monterar user-secrets read-only, så samma nyckel används där.
I produktion sätts den som miljövariabel `Supabase__SecretKey` i hostingmiljöns
hemlighetshantering.

API:t startar även utan nyckel; lagringen validerar konfigurationen först när den används
och svarar då med ett tydligt fel i loggen (utan nyckelns värde).

### Rotera eller spärra nyckeln

Skapa en ny secret key i Dashboard, uppdatera user-secrets/miljövariabeln, starta om API:t
och ta sedan bort den gamla nyckeln. Läcker en nyckel: ta bort den i Dashboard direkt –
det spärrar den omedelbart.

## Konfiguration

| Nyckel | Var | Standard |
|---|---|---|
| `Supabase:Url` | `appsettings.json` | – |
| `Supabase:SecretKey` | user-secrets / miljövariabel | – (krävs) |
| `Supabase:KnowledgeBucket` | valfri | `knowledge-documents` |

## Kända begränsningar

- Raderas en kunskapsbas eller ett företag direkt i databasen tas dokumentraderna bort
  (cascade), men filerna ligger kvar i Storage. Det finns i dag inga endpoints som raderar
  kunskapsbaser eller företag; när sådana byggs måste de även städa Storage.
