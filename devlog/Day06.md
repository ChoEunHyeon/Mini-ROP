# Ex008 "로봇이 스피드게이트에 진입하는 순간 보행자가 새치기하여 광센서(IR) 1회 통과권이 조기 소진되었을 때"

> [!NOTE]
> 현장 상황: 로비에서 보안 구역(`N3_SECURE`)으로 진입하려는 로봇(`AMR-01`)이 오피스 출입통제 스피드게이트(`GATE-01`)를 통과하려 함. 일반 사원증 태깅과 동일한 기본 모드는 적외선(IR) 광센서에 객체 1회 통과가 감지되면 뒷사람의 무단 진입을 막기 위해 `0.5초` 만에 유리 날개(Flap)를 즉시 닫도록 설계되어 있으며, 열린 게이트 틈으로 급한 보행자가 로봇 앞을 가로질러 먼저 통과(새치기)하는 돌발 상황이 발생함

---

## 1. 방어 OFF — 일반 1회 열림(`OPEN_ONCE`) 호출로 인한 유리 플랩 급폐쇄 및 로봇 정면충돌
> [!CAUTION]
> 방어 OFF: 관제 서버(ROP)가 스피드게이트에 일반 1회 통과 펄스(`OPEN_ONCE`)만 보내고, 대기선 분할 없이 보안 구역까지의 경로(`N1_LOBBY→N2_GATE_WAIT→N3_SECURE`)를 일괄 하달함. 로봇이 게이트로 진입하는 순간 새치기한 선행 보행자가 IR 광센서(`IR #1`)를 먼저 끊으면서 1회 통과권이 조기 소진되고, 즉시 닫힌 유리 플랩과 뒤따라 진입하던 로봇이 정면충돌하여 비상 정지(`E-STOP`) 사고 발생

<p align="center">
  <img src="./images/08OFF.gif" width="820" alt="방어 OFF 시연" />
</p>

---

## 2. 방어 ON — 로봇 통과 세션 홀드(`ROBOT_PASS_HOLD`) 및 IR 통과 카운트 기반 무단 통과(Tailgating) 보안 감사
> [!TIP]
> 방어 ON: 관제 서버가 로봇을 게이트 직전 대기선(`N2_GATE_WAIT`)에 먼저 정차(`updateId: 1`)시킨 뒤, 스피드게이트에 로봇 전용 통과 세션(`ROBOT_PASS_HOLD`)을 열어 IR 감지 시에도 플랩 자동 닫힘을 억제하고 통과 객체 수 카운팅을 시작함. 홀드 확인 후 주행 구간을 보안 구역(`N2_GATE_WAIT→N3_SECURE`, `updateId: 2`)으로 연장해 보행자가 새치기하더라도 물리적 충돌 없이 안전하게 통과시키며, 로봇 안착 확인 후 게이트를 폐쇄(`CLOSE_RELEASE`)함과 동시에 세션 중 누적된 IR 통과 수(`IrPassCount: 2` > 인가 `1`)를 대조하여 보안 관제실로 무단 동반 통과 경보(`TAILGATING_SECURITY_ALERT`)를 즉시 발령함
****
<p align="center">
  <img src="./images/08ON.gif" width="820" alt="방어 ON 시연" />
</p>

---
### 실제 현장과 다른 점: 중앙 ACS 보안 DB를 경유하지 않고 게이트 단말의 하위 인터페이스(RS-485/Dry Contact I/O)를 저지연 MQTT로 브릿지하는 Edge 어댑터를 `SpeedGateAgent`로 추상화했으며,<br/>`OnBeforeNodeArrivalAsync` 훅 내부에서 `SimulatePedestrianCutInAsync()`를 호출해 로봇 통과 직전 보행자가 광센서를 먼저 가로지르는 상황을 재현함
---

### **요약:** 출입통제 설비의 1인 통과 보안 로직과 로봇 주행 안전이 상충하는 구간에서, 로봇 전용 세션 홀드로 물리적 충돌(Safety)을 선제 방어하고 광센서 통과 수 사후 대조로 보안 구역 무력화(Security)까지 보완하는 이중 방어 아키텍처

---

## 다이어그램
```mermaid
%%{init: {"flowchart": {"wrappingWidth": 500, "padding": 20}}}%%
flowchart TB
    subgraph Process["MiniROP.exe"]
        direction TB

        subgraph SlotB["Slot B: RopServer (RopMqtt)"]
            direction TB
            Guard["[스피드게이트 통과 세션 제어기]<br/>1. 로봇 N2_GATE_WAIT 대기선 분할 이동<br/>2. 게이트 ROBOT_PASS_HOLD 확인 후 통과 연장"]
            Audit["[통과 검증 & Tailgating 보안 감사기]<br/>N3_SECURE 안착 확인 후 CLOSE_RELEASE 하달<br/>IrPassCount(2) > 1 감지 시 보안실 경보 발령"]

            Guard -->|"통과 완료 state 확인"| Audit
        end

        subgraph Broker["MqttBroker (TCP :21883)"]
            M_Node["내장 MQTT 이벤트 버스<br/>vda5050/v2/agv/+ 및 facility/v1/gate/+ 저지연 중계"]
        end

        subgraph BottomSlots["현장 설비 & 로봇 계층"]
            direction LR
            SlotC["Slot C: SpeedGateAgent (GATE-01)<br/>게이트 I/O-MQTT Edge 어댑터<br/>세션 홀드 중 플랩 급폐쇄 억제 & IR 카운트 누적"]
            SlotD["Slot D: AmrAgent (AMR-01)<br/>1차: N1_LOBBY → N2_GATE_WAIT 정차<br/>2차: 보행자 새치기 속 무충돌 N3_SECURE 진입"]
        end

        %% 상하 순서 강제 고정
        SlotB ~~~ Broker
        Broker ~~~ BottomSlots

        SlotB ==>|"1. 대기선 이동(updateId:1) &<br/>ROBOT_PASS_HOLD 발행"| Broker
        Broker ==>|"2. 플랩 개방 고정 & IR 감사 시작"| SlotC
        SlotC -.->|"3. HELD_FOR_ROBOT_SESSION 보고"| Broker
        Broker ==>|"4. 통과 연장(updateId:2) &<br/>폐쇄 후 IR 초과(2명) 보안 경보"| SlotD
    end

    style Guard fill:#5b21b6,stroke:#a78bfa,stroke-width:2px,color:#ffffff
    style Audit fill:#1e293b,stroke:#64748b,stroke-width:1px,color:#cbd5e1
```