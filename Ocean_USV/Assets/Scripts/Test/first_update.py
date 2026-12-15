"""第二课 · 同一个神经元，手算一次更新，再与 PyTorch 对照。

运行时最前面的 4 行来自 first_gradient.py 中原有的打印语句。
"""

import math

from first_gradient import neuron


def manual_step(east, west, params, r_east, r_west, lr):
    w1, w2, b = params
    p, dp_dw1, dp_dw2, dp_db = neuron(east, west, w1, w2, b)

    # TODO 1  对 loss = -(p * r_east + (1 - p) * r_west) 求导
    # 用两个奖励变量写通式，换到海域 A 也要能用。
    dloss_dp = (1-p)*r_west-p*r_east
    if dloss_dp is Ellipsis:
        return None

    # 从动作概率的梯度得到损失的梯度
    g1 = dloss_dp * dp_dw1
    g2 = dloss_dp * dp_dw2
    gb = dloss_dp * dp_db

    # TODO 2  用同一次计算出的梯度和学习率 lr 更新这三个参数
    new_w1 = w1-lr*g1
    new_w2 = w2-lr*g2
    new_b = b-lr*gb
    if Ellipsis in (new_w1, new_w2, new_b):
        return None
    return new_w1, new_w2, new_b


def torch_step(east, west, params, r_east, r_west, lr):
    import torch

    theta = torch.tensor(params, dtype=torch.float64, requires_grad=True)
    optimizer = torch.optim.SGD([theta], lr=lr)
    optimizer.zero_grad()

    w1, w2, b = theta
    p = torch.sigmoid(w1 * east + w2 * west + b)
    loss = -(p * r_east + (1 - p) * r_west)

    loss.backward()
    print("PyTorch 损失梯度", theta.grad.tolist())
    optimizer.step()
    return tuple(theta.detach().tolist())


def check(area, east, west, r_east, r_west):
    # 两次自检都从相同初值开始，互不继承参数。
    params = (1.0, 0.0, 0.0)
    lr = 0.1
    print(f"\n海域 {area}，输入 ({east}, {west})")
    new_params = manual_step(east, west, params, r_east, r_west, lr)
    if new_params is None:
        print("请先补完 manual_step 中的四个省略号。")
        return False

    print("手写更新结果", new_params)
    before = neuron(east, west, *params)[0]
    after = neuron(east, west, *new_params)[0]
    print(f"向东概率 {before:.4%} → {after:.4%}")
    reference = torch_step(east, west, params, r_east, r_west, lr)
    ok = all(math.isclose(a, b, abs_tol=1e-9) for a, b in zip(new_params, reference))
    print("与 PyTorch 一致" if ok else f"请检查更新方向和学习率，PyTorch 得到 {reference}")
    return ok


if __name__ == "__main__":
    if check("B", 1, 0, -1, 10):
        check("A", 0, 1, 10, -1)
