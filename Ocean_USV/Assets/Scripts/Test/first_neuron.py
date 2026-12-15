import math
import random

def policy(east, west):

    w1 = -2
    w2 = 2
    b = 0

    # 完成加权求和
    z = w1*east+w2*west+b

    # 完成 Sigmoid 计算
    p_east = 1/(1+math.exp(-z))

    # 计算向西的概率
    p_west = 1-p_east

    return p_east, p_west

def select_action(p_east):

    u = random.random()

    if u<p_east:
        action = '东'
    else:
        action = '西'
    return action

print(policy(0, 0))
print(policy(1, 0))
print(policy(0, 1))

p_east, p_west = policy(0, 1)

east_count = 0
west_count = 0

N = 10000

for i in range(N):

    action = select_action(p_east)

    if action == "东":
        east_count += 1
    else:
        west_count += 1

print("理论向东概率:", p_east)
print("实际向东频率:", east_count / N)

print("理论向西概率:", p_west)
print("实际向西频率:", west_count / N)