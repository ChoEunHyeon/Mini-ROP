"상위 시스템이 버그에 걸려 1초에 수백 번씩 API를 난사할 때"

현장 상황: 상위 WMS나 외부 설비 연동 모듈에 무한 루프 버그가 터져서, 허용치(시뮬레이터 기준 2초당 최대 3건)를 초과하는 4건 연속 폭주 요청이 서버로 쏟아집니다.

방어 OFF: 4건의 패킷이 아무 제지 없이 코어 비즈니스 로직과 MQTT 로봇 배차 구간까지 전부 뚫고 들어갑니다. 실제 운영 환경이라면 DB 커넥션과 메모리가 고갈되어 관제 서버 전체가 멈춥니다.

방어 ON: 요청이 실제 배차 코드(엔드포인트)에 닿기도 전에 서버 최전방 입구(ASP.NET Core 미들웨어)에서 4번째 요청을 즉시 가로채 튕겨냅니다(Short-Circuit). 이때 그냥 거절만 하는 것이 아니라 429 상태 코드와 Retry-After: 2("2초 뒤에 다시 오세요") 헤더를 함께 내려보내고, 클라이언트는 무작정 재시도하지 않고 정확히 2초를 기다린(Backoff) 뒤 재전송해 안전하게 처리받습니다.

설계 의도: 무거운 DB 조회나 JSON 파싱을 하기 전에 가벼운 앞단 파이프라인에서 과부하를 잘라내는 서버 보호 아키텍처와 클라이언트-서버 간 트래픽 제어 규약을 보여줍니다.



```mermaid
%%{init: {"flowchart": {"wrappingWidth": 400, "padding": 20}}}%%
flowchart TB
    subgraph Process["MiniROP.exe"]
        direction TB

        subgraph SlotA["Slot A: 상위 WMS Client "]
            A_Node["4건 연속 전송/ <br/> 429 수신 시 Retry-After(2초) 대기 후 재전송"]
        end

        subgraph Proxy["ChaosHttpHandler"]
            P_Node["송수신 패킷 및 응답 헤더 로깅"]
        end

        subgraph SlotB["Slot B: ROP 코어 서버"]
            direction TB
            MW["[선 진입 미들웨어] <br/>2초당 최대 3건 허용<br/>초과 시  즉시 429 반환"]
            Endpoint["[코어 엔드포인트]<br/>JSON 파싱 및 AMR 배차 로직 <br/>(폭주 트래픽 도달 전 보호됨)"]

            MW -->|"1~3번째만 통과 (next)"| Endpoint


        end

        %% 상하 순서 강제 고정
        SlotA ~~~ Proxy
        Proxy ~~~ SlotB

        SlotA ==>|"1. 4건 연속 전송"| Proxy
        Proxy ==>|"2. TCP (:5000)"| SlotB
        SlotB -.->|"3. 429 (Retry-After: 2)"| Proxy
        Proxy -.->|"4. 2초 대기 후 재시도"| SlotA
    end

    style MW fill:#5b21b6,stroke:#a78bfa,stroke-width:2px,color:#ffffff
    style Endpoint fill:#1e293b,stroke:#64748b,stroke-width:1px,color:#cbd5e1
```

2초를 측정할 가상 타이머를 추가
// LogAsync() 내부
if (Interlocked.Increment(ref _pauseDepth) == 1)
    _simClock.Stop(); // UI 연출(0.8초 대기)이나 [다음 패킷 ▶] 클릭을 기다리는 동안 시계 정지!

try
{
    // ... UI 렌더링 및 SlowMotion / SingleStep 대기 ...
}
finally
{
    if (Interlocked.Decrement(ref _pauseDepth) == 0)
        _simClock.Start(); // 대기가 끝나고 실제 코드가 달릴 때만 시계 다시 작동!
}
슬로우 모션 모드는 로그 1줄마다 0.8초씩 멈추고, 수동 1스텝 모드는 사용자가 버튼을 누를 때까지 수십 초도 멈춰 있습니다. 만약 현실 시계(DateTime.UtcNow)로 2초 제한을 걸면, 패킷 3개를 찍는 동안 이미 현실 시간 2.4초가 흘러버려서 4번째 패킷을 보낼 때 윈도우가 리셋되어 429가 절대 터지지 않는 버그가 생깁니다.

_ropApp.Use
_ropApp.MapPost(...) 같은 개별 API 엔드포인트보다 코드 상단에 먼저 등록되어, 모든 /api/v1 요청이 반드시 통과해야 하는 서버 정문 검문소입니다.


_pauseDepth의 역할: 클라이언트와 서버가 동시에 LogAsync를 중첩 호출하더라도, 가장 바깥쪽 대기가 완전히 끝났을 때(0이 될 때)만 시계를 다시 출발시키기 위한 원자적(Interlocked) 카운터입니다.

"로봇이 이미 무거운 짐을 싣고 달리고 있는데, 위에서 무조건 취소하라고 할 때"

현장 상황: 배차를 받은 AMR-01이 현장에서 이미 팔레트(PLT-990)를 상차하고 목적지로 주행 중(LOADED_MOVING, MQTT 상태 보고 완료)입니다. 그런데 현장 상황을 한 박자 늦게 파악한 상위 WMS가 DELETE /api/v1/orders/ORD-5001로 작업 취소를 요청합니다.

방어 OFF: 서버가 로봇의 물리적 적재 상태를 확인하지 않고 주문을 즉시 CANCELED로 지워버립니다. 작업 지시를 잃은 로봇은 짐을 실은 채 공장 복도 한가운데 멈춰 서고, 시스템상 주인이 사라진 유령 화물(Orphaned Cargo)과 주행로 병목이 발생합니다.

방어 ON: 패킷 형식이나 권한에는 아무 문제가 없지만, 서버 내부의 도메인 상태 머신(Domain Guard)이 현재 로봇 상태(LOADED_MOVING)와 취소 명령이 물리적으로 양립할 수 없음을 감지해 409 Conflict를 반환합니다. 동시에 응답 본문에 해결 절차(REROUTE_TO_RETURN_BUFFER)를 담아 알려주어, WMS가 강제 취소 대신 '하역 버퍼 구역으로 회송(반납)'하는 변경 절차로 안전하게 우회하도록 유도합니다.

설계 의도: 앞선 EX-002(429)이 서버 입구 미들웨어에서 막아야 하는 문제라면, EX-003(409)는 반드시 비즈니스 도메인 내부에서 설비의 물리적 상태(State Machine)와 대조해 막아야 하는 문제임을 대비시켜 보여줍니다.