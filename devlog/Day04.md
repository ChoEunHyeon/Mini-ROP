# Ex005 "교차로를 점유한 로봇이 배터리 단락으로 돌연사했을 때"

> [!NOTE]
> 현장 상황: 선행 로봇(`AMR-01`)이 외길 교차로(`N2`) 점유권(Node Lock)을 획득해 진입한 직후, 배터리 전원 단락으로 온보드 PC가 즉시 꺼짐(돌연사). 전원이 차단된 로봇은 스스로 고장 상태(`state`)를 보고할 수 없으며, 뒤따라오던 후속 로봇(`AMR-02`)이 동일 교차로 통과 경로(`N4→N2→N5`)로 진입을 시도함

---

## 1. 방어 OFF — 돌연사 미감지 및 교차로 무한 대기(Deadlock)
> [!CAUTION]
> 방어 OFF: LWT(유언장)가 설정되어 있지 않아 로봇의 통신이 끊겨도 브로커가 아무런 알림을 보내지 않음. 관제 서버(ROP)는 `AMR-01`이 여전히 교차로(`N2`)를 정상 통과 중인 것으로 오인해 Lock을 계속 유지하고, 후속 `AMR-02`는 진입 허가를 받지 못한 채 무한 대기에 빠져 물류 라인 전체에 데드락 발생

<p align="center">
  <img src="./images/05OFF.gif" width="820" alt="방어 OFF 시연" />
</p>

---

## 2. 방어 ON — MQTT LWT(유언 메시지) 감지 및 동적 우회 배차
> [!TIP]
> 방어 ON: 로봇이 브로커 최초 접속 시 VDA 5050 연결 토픽(`.../connection`)으로 LWT 유언장(`CONNECTIONBROKEN`)을 사전 등록해 둠. 정상 종료(`DISCONNECT`) 없이 세션이 단절되는 즉시 브로커가 관제 서버로 유언장을 대신 발행하고, 관제 서버는 `N2`의 대기 Lock을 회수해 고장 격리 구역으로 전환한 뒤 후속 `AMR-02`를 우회 경로(`N4→N6→N5`)로 즉시 재배차함

<p align="center">
  <img src="./images/05ON.gif" width="820" alt="방어 ON 시연" />
</p>

---

### 실제 현장과 다른 점, 단일 프로세스 안에서 물리적으로 전원을 끊을 수 없으니, SimulatePowerLossAsync()에서 TriggerLwtAsync를 명시적으로 호출해 브로커가 보낸 것처럼 동작시킴
$${\color{red}실제 현장과 다른 점, 단일 프로세스 안에서 물리적으로 전원을 끊을 수 없으니, SimulatePowerLossAsync()에서 TriggerLwtAsync를 명시적으로 호출해 브로커가 보낸 것처럼 동작시킴}$$
---

### **요약:** 전원이 끊긴 로봇은 스스로 장애를 보고할 수 없다는 물리적 한계를 브로커 계층의 대리 알림(MQTT LWT)과 관제 계층의 노드 고장 격리·우회 라우팅으로 해결하는 무중단 트래픽 제어 아키텍처

---

## 다이어그램
```mermaid
%%{init: {"flowchart": {"wrappingWidth": 500, "padding": 20}}}%%
flowchart TB
    subgraph Process["MiniROP.exe"]
        direction TB

        subgraph SlotB["Slot B: RopServer (RopMqtt)"]
            direction TB
            Guard["[LWT 감지 & 트래픽 제어기]<br/>전체 연결 상태 구독 (agv/+/connection)<br/>CONNECTIONBROKEN 수신 시 N2 고장 격리"]
            Route["[동적 우회 배차 엔진]<br/>AMR-02 우회 경로(N4→N6→N5) 하달"]

            Guard -->|"Lock 해제 및 격리 전환"| Route
        end

        subgraph Broker["MqttBroker (TCP :21883)"]
            M_Node["내장 MQTT 브로커 (LWT 보관소)<br/>정상 DISCONNECT 없는 비정상 단절 시<br/>맡겨둔 유언장(CONNECTIONBROKEN) 대리 발행"]
        end

        subgraph SlotD["Slot D: AmrAgent (AMR-01 / AMR-02)"]
            D_Node["AMR-01: 접속 시 LWT 등록 후 N2에서 전원 단락"]
            D_Node2["AMR-02:<br/> 1. 동일 교차로 통과 경로(`N4→N2→N5`)로 진입 시도<br/>2. 우회 경로 전달받고 N2 회피하여 이동"]
        end

        %% 상하 순서 강제 고정
        SlotB ~~~ Broker
        Broker ~~~ SlotD

        SlotD ==>|"1. CONNECT (LWT 등록)<br/>및 N2 위에서 돌연사"| Broker
        Broker -.->|"2. LWT 대리 발행<br/>(AMR-01/connection)"| SlotB
        SlotB ==>|"3. 우회 경로 발행<br/>(AMR-02/order)"| Broker
        Broker ==>|"4. 우회 주행 전달<br/>(N4→N6→N5)"| SlotD
    end

    style Guard fill:#5b21b6,stroke:#a78bfa,stroke-width:2px,color:#ffffff
    style Route fill:#1e293b,stroke:#64748b,stroke-width:1px,color:#cbd5e1
```