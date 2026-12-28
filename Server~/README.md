# 랭킹 서버 (REST) 와 클라이언트 연동

결과 화면의 `RunResult`(클리어 여부·클리어 시간·처치 수·누적 사망)를 소형 REST 서버에 등록하고 상위 기록을 조회한다.
서버는 ASP.NET Core minimal API, 클라이언트는 `UnityWebRequest` + UniTask다.

> **먼저 읽을 한계:** 이 프로젝트에는 서버 권위가 없다. 판 토큰을 보낸 요청은 클라이언트의 클리어 시간을 **서버가 시작·종료 호출 사이에서 잰 시간과 교차 검증**하지만,
> 실제로 플레이했는지는 확인하지 못한다. 기본 설정(`RequireRunToken=false`)은 토큰 없는 요청도 받고, **게임은 아직 토큰을 보내지 않는다.** 자세한 내용은 [한계](#한계) 참고.

폴더 이름 끝의 `~` 때문에 Unity는 이 폴더를 임포트하지 않는다.

## 구성

```
Server~/
├─ RankingServer/          ASP.NET Core minimal API (외부 NuGet 없음, SDK 내장 기능만 사용)
├─ RankingServer.Tests/    서버 API 테스트 (실제 Kestrel + HttpClient, 콘솔 어서션)
├─ RankingClient.Core/     Assets/Scripts/Ranking/Core 를 .NET Standard 2.1 + C# 9 로 컴파일하는 호환성 점검 프로젝트
├─ RankingClient.Tests/    클라이언트 코어 테스트 (가짜 전송 계층) + 실제 서버 통합 테스트
└─ Project3D.Server.sln

Assets/Scripts/Ranking/
├─ Core/                   UnityEngine 비의존 순수 C# — 재시도·타임아웃·실패 분류
│   ├─ IRankingClient, RankingClient   등록/조회 + 재시도 로직
│   ├─ IHttpTransport, IAsyncDelay     전송/지연 추상화 (경계)
│   ├─ RunTokenSession                 판 토큰을 등록에 쓸 수 있는지 판단
│   ├─ RankingResult<T>, RankingFailure 성공/실패를 값으로 반환
│   └─ MiniJson                        응답 해석용 최소 JSON 파서
└─ Unity/                  얇은 어댑터
    ├─ UnityWebRequestTransport        IHttpTransport 의 UnityWebRequest 구현
    ├─ UniTaskDelay                    IAsyncDelay 의 UniTask 구현
    └─ RankingService                  ServiceLocator 로 조회하는 UniTask 진입점
```

## 실행

.NET SDK 8 이상과 .NET 8 런타임이 필요하다 (Ubuntu: `apt install dotnet-sdk-8.0`).

```bash
dotnet run --project Server~/RankingServer
```

기본 주소는 `http://localhost:5080`. 주소와 설정은 명령줄이나 환경 변수로 덮어쓴다.

```bash
# 모든 네트워크 인터페이스에서 받기 (실기기/에뮬레이터에서 접속할 때)
dotnet run --project Server~/RankingServer -- --urls http://0.0.0.0:5080

# 기록을 파일에 저장 (재시작해도 유지)
dotnet run --project Server~/RankingServer -- --Ranking:StorePath=Server~/data/runs.jsonl
```

### 테스트

```bash
dotnet build Server~/Project3D.Server.sln
dotnet run --project Server~/RankingServer.Tests --no-build
dotnet run --project Server~/RankingClient.Tests --no-build
```

실패가 있으면 종료 코드가 1이다. 외부 테스트 프레임워크 없이 콘솔 어서션으로 작성했다.

## API

공통: 요청·응답 본문은 JSON(`camelCase`). 오류는 `{ "error": "<코드>", "message": "...", "fields": { ... } }` 형식이다.

| 메서드 | 경로 | 설명 |
|---|---|---|
| `POST` | `/runs/start` | 판 시작. 판 토큰 발급 |
| `POST` | `/runs/{token}/finish` | 판 종료(클리어·사망) |
| `POST` | `/runs` | 한 판의 결과 등록 |
| `GET` | `/rankings?top=N` | 순위 상위 N개 조회 (기본 10, 1~100) |
| `GET` | `/health` | 생존 확인 |

### POST /runs/start, POST /runs/{token}/finish

요청 본문은 없다. 응답은 두 호출 모두 `{"runToken":"<32자리 16진수>"}`이다. 서버는 두 호출이 도착한 시각을 단조 시계(`TimeProvider.GetTimestamp`)로 재므로, 서버의 시스템 시각이 바뀌어도 판 시간은 달라지지 않는다.

| 호출 | 상태 | 의미 | 오류 코드 |
|---|---|---|---|
| start | `201` | 토큰 발급 | |
| start | `507` | 대기 중인 판이 한도에 도달 | `too_many_pending_runs` |
| finish | `200` | 끝 시각 기록. 다시 불러도 **처음 값을 유지** | |
| finish | `404` | 없거나 만료되었거나 이미 등록에 쓰인 토큰 | `run_not_found` |

start는 호출할 때마다 새 토큰을 만든다. 재시도로 남은 토큰은 쓰이지 않고 만료된다.
대기 중인 토큰은 메모리에만 두므로 **서버를 재시작하면 모두 사라진다.** 길어야 몇 시간짜리 값이고, 단조 시계 값은 재부팅을 넘어 비교할 수 없어 저장하지 않았다.

### POST /runs

```json
{
  "requestId": "a1b2c3d4e5f60718",
  "playerName": "Hero",
  "isCleared": true,
  "elapsedSeconds": 123.4,
  "killCount": 6,
  "totalDeaths": 0,
  "runToken": "3f9c1b0e7a2d4c58a1b6e0d9c4f27a11"
}
```

- `runToken`: **선택.** `/runs/start`에서 받은 토큰. 있으면 `RequireRunToken` 값과 상관없이 검사한다.
  종료 호출까지 된 토큰이어야 하고, `elapsedSeconds`와 서버가 잰 시간의 차이가 `ElapsedToleranceSeconds` 이내여야 한다.
  토큰은 **등록에 성공할 때 소비**된다. 거절된 요청은 토큰을 소비하지 않는다. 같은 `requestId`·같은 내용의 재시도는 토큰이 소비된 뒤에도 `200`이다.
- `requestId`: **클라이언트가 생성하는 멱등 키.** 8~64자, 영문·숫자·`-`·`_`. 재시도할 때 같은 값을 보낸다.
- `playerName`: 앞뒤 공백을 제거한 뒤 1~16자, 제어 문자 불가. (`RunResult`에는 이름이 없어 이 API에서 추가한 필드다.)
- `isCleared`, `elapsedSeconds`, `killCount`, `totalDeaths` 네 필드는 `RunResult`의 `IsCleared`, `ElapsedSeconds`, `KillCount`, `TotalDeaths`에 대응한다.

| 상태 | 의미 | 본문 |
|---|---|---|
| `201` | 새로 등록됨 | `{"requestId":"…","rank":1,"totalRanked":1,"duplicate":false}` |
| `200` | 이미 등록된 요청의 재시도 (같은 ID, 같은 내용) | 같은 형식, `"duplicate": true` |
| `400` | JSON 형식 오류, 필드 타입 불일치(예: 숫자 자리에 문자열) | `invalid_json` |
| `409` | 같은 `requestId`로 **다른 내용**이 이미 등록됨 | `request_id_conflict` |
| `413` | 본문이 한도(2048바이트) 초과 | `payload_too_large` |
| `415` | `Content-Type` 이 `application/json` 이 아님 | `unsupported_media_type` |
| `422` | 값 검증 실패 | `validation_failed` + `fields` |
| `422` | `RequireRunToken=true`인데 `runToken`이 없음 | `run_token_required` |
| `422` | 없거나 만료되었거나 이미 사용한 `runToken` | `run_token_invalid` |
| `422` | 종료 호출이 없는 판 | `run_not_finished` |
| `422` | `elapsedSeconds`가 서버가 잰 시간과 허용 오차를 넘게 다름 | `elapsed_mismatch` |
| `507` | 저장 한도(기본 10,000건) 도달 | `store_full` |

`rank`는 클리어한 기록에만 있다. 클리어하지 못한 판은 등록은 되지만(`201`) 순위에는 오르지 않아 `rank`가 `null`이다.
중복 요청의 `rank`는 등록 당시의 값이 아니라 **지금 시점의 순위**다.

검증 실패 예 (`422`):

```json
{"error":"validation_failed","message":"요청 값이 올바르지 않습니다.","fields":{"elapsedSeconds":"음수일 수 없습니다."}}
```

### GET /rankings

```json
{
  "totalRanked": 1,
  "entries": [
    { "rank": 1, "playerName": "Hero", "elapsedSeconds": 123.4, "killCount": 6, "submittedAt": "2026-12-09T05:48:14.1700737+00:00", "verified": false }
  ]
}
```

순위는 **클리어 시간이 짧은 순 → 처치 수가 많은 순 → 먼저 등록한 순**이다. 마지막 기준이 있어 동률이어도 순위가 겹치지 않는다.
`verified`는 판 토큰 검사를 통과해 등록된 기록이면 `true`다. 순위는 `verified`와 상관없이 함께 매기고, 게임 화면은 이 값을 표시하지 않는다.
`top`이 정수가 아니거나 1~100을 벗어나면 `422`.

### 서버 검증 한도 (`appsettings.json`의 `Ranking`)

| 항목 | 기본값 | 비고 |
|---|---|---|
| `MinClearSeconds` | 5 | 클리어한 판에만 적용. 사망한 판은 시작 직후 죽을 수 있어 제외 |
| `MaxElapsedSeconds` | 3600 | 모든 판에 적용 |
| `MaxKillCount` / `MaxTotalDeaths` | 1000 | 0 이상 |
| (고정 규칙) | | 클리어한 판은 처치 수 ≥ 1 (보스 포함) |
| `MaxPlayerNameLength` | 16 | |
| `MaxBodyBytes` | 2048 | |
| `MaxStoredRuns` | 10000 | |
| `RequireRunToken` | `false` | `true`면 토큰 없는 등록을 거절 |
| `ElapsedToleranceSeconds` | 2 | `MinClearSeconds`보다 작아야 한다. 크면 시작 직후 끝낸 판이 통과한다 |
| `MaxPendingRuns` | 10000 | 시작했고 아직 등록하지 않은 판의 최대 수 |
| `PendingRunTtlSeconds` | 7200 | 시작부터의 만료 시간. `MaxElapsedSeconds`에 이름 입력 시간을 더한 것보다 길어야 한다 |
| `StorePath` | `null` | `null`이면 메모리에만 저장 |

기본값은 이 게임의 실제 클리어 시간을 측정해서 정한 것이 아니라 임의로 둔 값이다. 던전 구성이 바뀌면 `MinClearSeconds`부터 조정해야 한다.

## 클라이언트

```csharp
if (ServiceLocator.TryGet(out RankingService ranking))
{
    // result.IsSuccess 가 아니어도 예외는 없다. Failure 로 안내 문구만 정하고 흐름은 계속 진행한다
    RankingResult<SubmitReceipt> result = await ranking.SubmitAsync(session.LastResult, "Player", token);

    if (result.IsSuccess)          { /* result.Value.Rank 등 */ }
    else if (result.Failure == RankingFailure.Offline) { /* "오프라인입니다" */ }
}
```

- 서버 주소 기본값은 `http://localhost:5080`. 바꾸려면 `RankingService.Configure(new RankingClientOptions { BaseUrl = "http://<PC의 IP>:5080" })`.
  실기기에서 `localhost`는 기기 자신을 가리키므로 PC의 IP를 써야 한다.
- 기본 정책: 시도당 타임아웃 5초, 총 3회 시도, 백오프 0.5초 → 1초(상한 4초, ±20% 편차).
  최악의 경우 대기는 약 16.5초(3×5 + 0.5 + 1)이므로 **UI는 이 호출을 기다리지 않고 진행**하도록 쓴다.
- 결과 씬의 랭킹 패널(`RankingPanelUI` + `RankingPanelPresenter`)이 이 서비스를 호출한다. 상위 5개를 조회하고, 클리어한 판은 이름(영문·숫자 16자)을 입력해 등록한다.
  등록에 실패하면 이름을 잠근 채 다시 보낼 수 있어 같은 요청 ID가 유지된다(서버가 거절한 경우만 이름 수정 가능).

### 판 토큰

```csharp
var run = new RunTokenSession(client);   // 판마다 새로 만든다
_ = run.StartAsync();                    // 판을 시작하는 순간
Task<string> token = run.FinishAsync();  // 클리어·사망한 순간
// 등록할 때
var submission = RunSubmission.Create(name, cleared, elapsed, kills, deaths, await token);
```

`FinishAsync`는 시작과 종료가 **모두 첫 시도에 1.5초 안에** 성공했을 때만 토큰을 돌려주고, 아니면 `null`이다.
`null`이면 토큰 없이 등록되어 미검증 기록이 된다(`RequireRunToken=true`면 거절된다).
게임(`DungeonRunController`, `RankingService`)에는 아직 연결하지 않았다.

#### 허용 오차 2초의 근거

서버가 잰 시간과 클라이언트가 잰 시간의 차이는 **종료 호출의 지연 − 시작 호출의 지연**이다.

- 시작 호출은 재시도까지 가면 최대 약 16.5초 늦게 성공할 수 있다. 이만큼을 오차로 덮으면 `MinClearSeconds`(5초)보다 커져서, 시작 직후 끝낸 판이 통과한다.
- 그래서 오차를 키우지 않고, 지연이 크거나 재시도한 판은 **토큰을 버린다.** 쓰는 토큰은 두 지연이 각각 0~1.5초이므로 차이도 1.5초를 넘지 않는다.
- 남는 0.5초는 프레임 시점 차이 등을 위한 여유다. 1.5초와 2초는 측정해서 정한 값이 아니다.

### 실패 분류

| `RankingFailure` | 상황 | 재시도 |
|---|---|---|
| `Offline` | 연결 실패, DNS 실패, 연결 거부 | O |
| `Timeout` | 시도당 제한 시간 초과, HTTP 408 | O |
| `ServerError` | HTTP 5xx, 429 | 500·502·503·504·429 만 O (501·507 등은 X) |
| `Rejected` | 그 외 4xx (검증 실패, ID 충돌 등) | X — 같은 요청을 다시 보내도 결과가 같다 |
| `InvalidResponse` | 2xx인데 본문을 해석할 수 없음 | X |
| `Canceled` | 호출한 쪽이 취소 | X |
| `Unexpected` | 예상하지 못한 예외 | X |

## 설계 결정 (문제 → 선택 → 결과)

### 재시도가 기록을 두 번 등록할 수 있다

- **문제:** 서버가 요청을 처리한 뒤 응답이 유실되면 클라이언트는 실패로 보고 재시도한다. 그냥 다시 보내면 같은 판이 두 번 올라간다.
- **선택:** 클라이언트가 요청 ID(GUID)를 **한 번만** 만들어 모든 시도에 같은 값으로 보내고, 서버가 이 값으로 중복을 막는다.
  같은 ID에 같은 내용이면 `200`으로 기존 결과를 돌려주고(재시도로 판단), 내용이 다르면 `409`로 거절한다(ID 재사용 오류).
  `RankingService`는 같은 `RunResult`·이름으로 다시 호출되면 같은 `RunSubmission`을 재사용한다.
- **결과:** 통합 테스트에서 첫 응답을 일부러 유실시켜도 재시도 후 서버에 **정확히 1건**만 등록되고, 클라이언트는 `IsDuplicate == true`로 성공을 받는다.
  같은 ID를 40개 병렬로 보내도 `201`은 1개뿐이다(저장소 전체를 하나의 lock으로 직렬화).

### 재시도 로직을 Unity 없이 검증하고 싶다

- **문제:** 재시도·타임아웃 분기는 `UnityWebRequest`와 섞이면 Unity 에디터 없이는 검증할 수 없다.
- **선택:** 로직을 **UnityEngine 비의존 순수 C#**(`RankingClient`)과 **얇은 어댑터**(`UnityWebRequestTransport`)로 나누고, 경계를 `IHttpTransport`로 둔다.
  게임 타입(`RunResult`)도 코어에 들이지 않고 전송용 `RunSubmission`으로 바꿔 넘긴다.
  코어의 소스는 `RankingClient.Core` 프로젝트에서 .NET Standard 2.1 + C# 9 로 컴파일해 Unity 6이 허용하는 범위 안에 있는지 점검한다.
- **결과:** 가짜 전송 계층으로 재시도·백오프·타임아웃·취소·실패 분류를 에디터 없이 테스트한다.
  코어에 결함을 일부러 넣는 변이 점검(503 재시도 제외, 타임아웃 시 abort 누락, 백오프 상한 제거 등 5종)에서 테스트가 전부 실패로 잡아냈다.

### 타임아웃·대기를 `Task.Delay`로 만들면 WebGL에서 멈춘다

- **문제:** 이 프로젝트는 WebGL 빌드가 있다. `Task.Delay`와 `CancellationTokenSource.CancelAfter`는 스레드 타이머를 쓰는데 WebGL에는 스레드가 없다.
  타임아웃이 영원히 만료되지 않고, 재시도 대기가 끝나지 않을 수 있다.
- **선택:** 지연을 `IAsyncDelay`로 주입받는다. Unity에서는 PlayerLoop 기반 `UniTask.Delay`로 구현하고(`UniTaskDelay`), 테스트에서는 즉시 끝나는 가짜로 대체한다.
  코어는 "전송 Task"와 "타이머 Task"를 `Task.WhenAny`로 경쟁시키고, 타이머가 이기면 연결된 취소 토큰으로 진행 중인 요청을 중단시킨다.
- **결과:** 코어에 스레드 타이머가 없다. 테스트에서 타임아웃 시 진행 중인 요청의 취소 토큰이 실제로 취소되는지 확인한다.
  실제 타이머를 쓴 통합 테스트(응답 없는 서버, 시도당 300ms × 2회)는 `Timeout`으로 끝나며, 걸린 시간이 0.6~3초 범위(기대값 약 0.65초)인지 단언한다.
  **WebGL에서 실제로 도는지는 검증하지 못했다.**

### 네트워크 실패가 UI 흐름을 막으면 안 된다

- **문제:** 랭킹은 결과 화면의 부가 기능이다. 서버가 죽었다고 RETRY/TITLE 버튼이 멈추면 안 된다.
- **선택:** 모든 공개 메서드가 예외 대신 `RankingResult<T>`(성공 여부, 실패 분류, 메시지, 서버 오류 코드, HTTP 상태, 시도 횟수)를 돌려준다.
  취소도 예외가 아니라 `Canceled` 값이다. 인자가 `null`인 프로그래밍 오류만 예외다.
- **결과:** 전송 계층의 예상 밖 예외, 동기 예외, 해석 불가 응답까지 모두 `Unexpected`/`InvalidResponse`로 값이 되어 돌아온다.
  타임아웃 뒤에 늦게 실패한 전송 Task의 예외가 `UnobservedTaskException`으로 새는지 마지막 테스트에서 확인한다(누수 코드를 일부러 넣으면 이 테스트가 실패한다).

### 재시도할 것과 하지 말 것

- **문제:** 무조건 재시도하면 검증 실패 같은 영구 오류를 3번 두드린다. 반대로 재시도하지 않으면 일시적 장애에 약하다.
- **선택:** 일시적일 가능성이 있는 것(연결 실패, 타임아웃, 408/429/500/502/503/504)만 재시도한다.
  저장 한도 초과는 재시도로 풀리지 않으므로 503이 아니라 `507`을 쓴다. 그래서 클라이언트가 재시도하지 않는다.
- **결과:** 상태 코드 표 테스트로 분류와 시도 횟수를 고정해 두었다. (예: 422 → 1회, 503 → 3회, 507 → 1회)

### 본문 크기 제한이 chunked 전송에서 500이 되었다 (테스트가 잡은 버그)

- **문제:** `Content-Length` 헤더만 믿고 크기를 막으면 헤더가 없는(chunked) 전송이나 거짓 헤더로 우회된다.
  그래서 실제로 읽은 바이트로도 막았는데, Kestrel의 자체 한도가 내 검사보다 먼저 예외를 던지고 전역 예외 처리기가 이를 `500`으로 바꿔 버렸다.
- **선택:** 읽는 단계에서 해당 예외(413)를 잡아 같은 `413 payload_too_large` JSON으로 응답한다.
- **결과:** chunked 4KB 전송이 `413`을 받는 테스트를 추가했다. 이 버그는 처음 실행한 테스트에서 발견됐다.

### 저장은 메모리 + JSON Lines

- **문제:** 포트폴리오용 소형 서버에 DB를 붙이면 외부 의존이 늘고 실행이 번거롭다. 메모리만 쓰면 재시작 시 모두 사라진다.
- **선택:** 기본은 메모리, `StorePath`를 주면 기록 한 건을 한 줄씩 이어 쓰는 JSON Lines를 쓴다. 전체를 다시 쓰는 방식이 아니라 건당 O(1)이다.
  디스크 기록이 성공한 뒤에만 메모리를 바꿔 "실패 응답인데 기록은 남는" 상태를 피한다. 시작할 때 깨진 줄(강제 종료로 잘린 마지막 줄 등)은 건너뛰고 경고만 남긴다.
- **결과:** 재시작 후 기록과 순위가 복원되고, 같은 요청 ID가 여전히 중복으로 처리되며, 잘린 줄이 있어도 서버가 시작되는 것을 테스트로 확인한다.

### 루트 `.gitignore`가 서버 프로젝트 파일을 무시한다

- **문제:** Unity용 루트 `.gitignore`가 `*.csproj`, `*.sln`을 무시한다. 서버 프로젝트 파일이 커밋에서 빠진다. 또 루트의 `/[Oo]bj/`는 루트에만 적용되어 `Server~/*/obj`는 무시되지 않는다.
- **선택:** 기존 `.gitignore`를 고치지 않고 `Server~/.gitignore`를 새로 두어 `*.csproj`·`*.sln`은 예외 처리, `bin/`·`obj/`·저장 파일은 무시한다. (하위 `.gitignore`가 상위 규칙보다 우선한다.)
- **결과:** 프로젝트 파일이 정상적으로 추적되고 빌드 산출물은 추적되지 않는다.

## 한계

- **서버 권위 부재: 클리어 시간은 서버가 잰 시간과 맞는지까지만 확인한다.** 시간은 클라이언트가 `Time.unscaledTime`으로 재서 보내고, 서버는 토큰이 있는 요청에 한해 자기가 잰 시간과 교차 검증한다.
  - **막는 것** (`RequireRunToken=true`일 때): 시작과 끝을 서버가 재므로, 실제로 걸리지 않은 시간을 한 번의 요청으로 올릴 수 없다. 속이려면 판 시간만큼(허용 오차 2초는 덜) 실제로 기다려야 한다.
  - **기본 설정(`false`)에서는 막지 못한다.** 토큰을 빼고 보내면 전처럼 아무 시간이나 등록된다. 달라지는 것은 `verified=false` 표시뿐이고 순위에는 함께 오른다.
    게임이 아직 토큰을 보내지 않아 기본값을 `false`로 두었고, 지금 게임이 등록하는 기록은 모두 미검증이다.
  - **못 막는 것:** 실제로 플레이했는지, `killCount`와 `totalDeaths`가 맞는지, 기다리기만 하고 낸 기록은 검증하지 못한다.
    `MinClearSeconds=5`는 여전히 실제 측정값이 아니라 임의의 값이라, 시작 호출 뒤 약 3초를 기다려 5초 클리어를 올릴 수 있다.
  - 진짜 부정 방지에는 전투를 서버가 시뮬레이션하거나, 입력·이벤트 로그를 보내 서버가 재현·검증하는 구조가 필요하며 이 프로젝트의 범위 밖이다.
- **정상 플레이가 미검증이 되거나 거절될 수 있다.** 시작·종료 호출이 늦거나 재시도한 판은 토큰을 쓰지 않는다.
  이름을 입력하는 동안 서버가 재시작되거나 토큰이 만료되면 등록이 거절되며, 클라이언트는 토큰을 빼고 다시 보내지 않는다.
- **인증 없음.** 누구나 아무 이름으로 등록할 수 있고, 한 사람이 요청 ID만 바꿔 계속 올릴 수 있다. 속도 제한(rate limit)도 없다.
  `MaxStoredRuns`와 `MaxPendingRuns`는 메모리 무한 증가를 막는 안전장치일 뿐이라, 악의적으로 채우면 정상 사용자의 등록이나 판 시작이 `507`로 막힌다.
  대기 토큰은 최대 2시간 자리를 차지하고, `RequireRunToken=true`라면 그동안 새 판은 등록할 수 없다.
- **평문 HTTP.** TLS가 없다. 공개 서버로 쓰려면 리버스 프록시 등으로 HTTPS를 붙여야 한다.
- **영속성이 약하다.** 단일 프로세스·단일 파일을 전제로 한다. 저장소 전체를 하나의 lock으로 직렬화하므로 동시성 확장이 안 되고, 파일은 기록이 늘어도 압축하지 않는다.
  여러 서버 인스턴스를 띄우면 중복 방지도 인스턴스 안에서만 유효하다.
- **플레이어 이름 필터링이 없다.** 제어 문자만 거른다. TextMeshPro는 `<b>` 같은 리치 텍스트 태그를 해석하므로, 이름을 UI에 표시할 때 `<noparse>`로 감싸거나 태그를 이스케이프해야 한다.
- **`Retry-After` 헤더를 읽지 않는다.** 429·503의 재시도 간격은 서버 지시가 아니라 클라이언트 백오프를 따른다.
- 서버 시각(`submittedAt`)은 서버 기준 UTC이며 클라이언트 시각을 쓰지 않는다. 시계 보정은 하지 않는다.

## 검증 상태

- Windows 11, .NET SDK 10 + .NET 8 런타임: 서버 API 테스트 13개(15회 연속), 클라이언트 코어 테스트 28개 통과.
- 랭킹 패널 Presenter 테스트 8개를 더해 36개 통과 (Windows, 2026-12-11).
- Linux, .NET SDK 8.0.134: 같은 테스트 통과 (413 응답의 `Connection: close` 추가 전).
- Linux, .NET SDK 8.0.134 (2026-12-28, 판 토큰 추가 후): 서버 테스트 28개, 클라이언트 테스트 46개(코어 38 + Presenter 8) 10회 반복 통과, `RankingClient.Core` 빌드 경고 0.
  시간 비교·토큰 소비·만료·lock·토큰 사용 판단을 일부러 깨는 변이를 넣어 테스트가 실패하는 것을 확인했다. `RunSessions` 내부 lock은 변이 확인을 하지 않았다.
- Unity 6000.3.13f1 Editor Play 모드: 로컬 서버로 등록·조회·거절(422)·오프라인·복구를 확인했다 (`docs/measurements.md` 11). 판 토큰 추가 전의 확인이다.
  `Allow downloads over HTTP`가 꺼진 상태에서도 에디터의 `http://localhost` 요청은 동작했다.

**검증하지 못한 것:** 판 토큰 추가 후의 Unity 컴파일, 게임과의 연결, Windows에서의 테스트, `UnityWebRequestTransport`의 본문 없는 POST,
앱이 백그라운드에 다녀온 판에서 `Time.unscaledTime`과 서버 시간의 차이, WebGL·Android 빌드에서의 동작, 다른 기기에서 PC의 IP로 접속하는 경우(평문 HTTP 허용 설정이 필요할 수 있다), 선택 항목이던 버전 체크/점검 상태 API는 만들지 않았다.
