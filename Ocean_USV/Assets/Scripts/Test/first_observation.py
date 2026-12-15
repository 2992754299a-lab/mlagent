"""第一课 · 无人艇能看到什么？直接运行本文件，修改 observe 再试。"""


def observe(boat, target):
    """模拟传感器。艇能探测本格和上、下、左、右各一格。"""
    x, y = boat
    tx, ty = target
    dx = abs(tx - x)  # 横向相隔几格
    dy = abs(ty - y)  # 纵向相隔几格

    detected = True if (dx+dy)<=1 else False  # TODO 只改这一行，用 dx 和 dy 写一个判断条件
    return x, y, detected


def step(boat, target, action):
    """只试第一步。这里的四个方向都在地图内。"""
    moves = {"东": (1, 0), "西": (-1, 0), "北": (0, 1), "南": (0, -1)}
    x, y = boat
    mx, my = moves[action]
    new_boat = (x + mx, y + my)
    observation = observe(new_boat, target)
    reward = 10 if observation[2] else -1
    return observation, reward


if __name__ == "__main__":
    start = (3, 2)
    action = "东"
    for area, target in [("A", (5, 2)), ("B", (1, 2))]:
        before = observe(start, target)
        after, reward = step(start, target, action)
        print(f"海域 {area}  {before} → 向{action} → {after}  奖励 {reward:+d}")

    print("传感器自检")
    cases = [
        ((3, 2), True),   # 本格
        ((4, 2), True),   # 正东
        ((2, 2), True),   # 正西
        ((3, 3), True),   # 正北
        ((3, 1), True),   # 正南
        ((4, 3), False),  # 斜对角
        ((5, 2), False),  # 东侧两格
        ((3, 0), False),  # 南侧两格
    ]
    passed = 0
    for target, expected in cases:
        actual = observe(start, target)
        if actual == (*start, expected) and type(actual[2]) is bool:
            passed += 1
        else:
            print(f"救生圈在 {target} 时，期望 {(*start, expected)}，实际 {actual}")
    print(f"通过 {passed}/{len(cases)} 项")
