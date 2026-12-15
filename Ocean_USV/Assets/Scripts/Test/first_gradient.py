import math


def neuron(east, west, w1, w2, b):

    # 前向传播
    z = w1 * east + w2 * west + b

    p = 1 / (1 + math.exp(-z))

    # Sigmoid 对 z 求导
    dp_dz = p*(1-p)

    # z 对各个参数求偏导
    dz_dw1 = east
    dz_dw2 = west
    dz_db = 1

    # 利用链式法则求最终梯度
    dp_dw1 = dp_dz*dz_dw1
    dp_dw2 = dp_dz*dz_dw2
    dp_db = dp_dz*dz_db

    return p, dp_dw1, dp_dw2, dp_db


result = neuron(1, 0, 1, 0, 0)

print("向东概率:", result[0])
print("w1的梯度:", result[1])
print("w2的梯度:", result[2])
print("b的梯度:", result[3])