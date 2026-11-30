gate: passed | mode=改造后做 | oracle=BPLE wheel contact and bracket joint rules, Unity ECS Play Mode | criteria=PartGameplayQA.Run("wheeldrive") | round=1 | status=done | date=2026-11-28

- 用真实轮胎接触点驱动大脚轮和普通动力轮，在物理步中把反向冲量传给碰到的履带刚体。检查离地再接触以及持续驱动。依据 F_WHEEL_DRIVE_20261128。
- 检查空支架与普通框分离、相邻支架连接、含可连接内件的支架保留连接。依据 F_BRACKET_LINK_20261128。

2026-11-28 两轮独立场景初始化和最终回归均通过上述断言。前两轮链节速度差最大约 0.02 m/s，共同通过速度、位移、反向传力判据。Unity Physics、Havok、Anvil 的最终链节速度分别为 −0.33、−0.31、−0.57 m/s，普通动力轮恢复后约 11.5 m/s。接触检测按各后端事件适配，大脚轮多接触时按法向负载分摊推力。支架框整车使用独立刚体。黏性轮保留短距离吸附探测，另跑 `PartGameplayQA.Run("stickywheel")` 验证通过。最终日志在 `Logs/bpsim-wheel-final-*.log`。

`savefile/Level_Sandbox_04_4` 以只读方式加载并在 Anvil 上启用 12 个动力轮，驱动 8.02 个模拟秒。持续接触的大脚轮达到 3.91 m/s。此回放没有覆盖其余后端的大型履带装配。人工停顿测试覆盖牵引恢复，自然掉帧的来源仍待定位。
