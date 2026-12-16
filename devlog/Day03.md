# Ex004 "Wi-Fi 로밍 중 옛날 주행 명령 패킷이 뒤늦게 다시 도착했을 때"

> [!NOTE]
> 현장 상황: 공장 내 이동 중인 로봇(AMR)이 공유기(AP) 사이를 이동할 때 Wi-Fi 로밍 순단이 발생함. 로봇은 이미 최신 연장 경로(`orderUpdateId: 2`, `N2→N3`)를 받아 주행 중인데, 앞서 무선 순단으로 수신 확인(`PUBACK`)이 유실되었던 과거 명령(`orderUpdateId: 1`, `N1→N2`)이 브로커의 MQTT `QoS 1` 재전송을 타고 뒤늦게 중복 유입됨

---

## 1. 방어 OFF — 과거 경로 덮어쓰기 및 역주행 사고
> [!CAUTION]
> 방어 OFF: 로봇이 명령의 버전 순서를 확인하지 않고 뒤늦게 들어온 옛날 경로(`N1→N2`)를 주행 제어기에 그대로 덮어씀. 이미 `N3`에 도달한 로봇이 지나온 `N1` 노드를 새 목적지로 착각해 급제동·역주행하며 뒤따라오던 로봇과 충돌 위험 발생

<p align="center">
  <img src="./images/04OFF.gif" width="820" alt="방어 OFF 시연" />
</p>

---

## 2. 방어 ON — VDA 5050 `orderUpdateId` 단조 증가 검증
> [!TIP]
> 방어 ON: 로봇 온보드 에이전트가 주행 경로를 반영하기 전에 VDA 5050 표준의 `orderUpdateId` 단조 증가 규칙(`수신 updateId <= 현재 updateId`)을 먼저 검사함. 현재(`2`)보다 작거나 같은 구버전 패킷(`1`)을 즉시 폐기해 `N3` 전진 주행을 흔들림 없이 유지하고, 관제 서버에는 `state` 토픽으로 폐기 결과(`STALE_UPDATE_IGNORED`)를 정상 보고함

<p align="center">
  <img src="./images/04ON.gif" width="820" alt="방어 ON 시연" />
</p>

---

### **요약:** 전송 계층(MQTT `QoS 1` 최소 1회 전송)만으로는 막을 수 없는 무선 구간 패킷 중복·순서 역전 문제를 응용 계층(VDA 5050 상태 머신 버전 검증)으로 방어하는 이동체 제어 아키텍처

---

## 다이어그램
```mermaid
%%{init: {"flowchart": {"wrappingWidth": 400, "padding": 20}}}%%
flowchart TB
    subgraph Process["MiniROP.exe"]
        direction TB

        subgraph SlotB["Slot B: RopServer (RopMqtt)"]
            B_Node["주행 구간 연장 명령 발행 (order)<br/>및 전체 로봇 상태 구독 (agv/+/state)"]
        end

        subgraph Broker["MqttBroker (TCP :11883)"]
            M_Node["내장 MQTT 브로커 (QoS 1)<br/>1. updateId:1 ➔ 2. updateId:2 ➔ 3. 지연된 updateId:1 재유입"]
        end

        subgraph SlotD["Slot D: AmrAgent (AMR-01)"]
            direction TB
            Guard["[VDA 5050 버전 검증]<br/>동일 OrderId 내 단조 증가 검사<br/>수신 updateId(1) <= 현재(2) 시 즉시 폐기"]
            Drive["[온보드 주행 제어기]<br/>BaseNodes 경로 갱신 및 모터 주행<br/>(구버전 덮어쓰기 및 역주행 차단됨)"]

            Guard -->|"신규/상위 updateId만 통과"| Drive
        end

        %% 상하 순서 강제 고정
        SlotB ~~~ Broker
        Broker ~~~ SlotD

        SlotB ==>|"1. PUBLISH (agv/AMR-01/order)"| Broker
        Broker ==>|"2. SUBSCRIBE 전달 (지연·중복 포함)"| SlotD
        SlotD -.->|"3. PUBLISH (agv/AMR-01/state)"| Broker
        Broker -.->|"4. 현재 주행 유지 및 폐기 상태 보고"| SlotB
    end

    style Guard fill:#5b21b6,stroke:#a78bfa,stroke-width:2px,color:#ffffff
    style Drive fill:#1e293b,stroke:#64748b,stroke-width:1px,color:#cbd5e1
```****