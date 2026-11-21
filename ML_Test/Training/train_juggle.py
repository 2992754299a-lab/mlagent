"""读取现有 YAML，启动 ML-Agents 训练。"""

from pathlib import Path
from mlagents.trainers.learn import parse_command_line, run_cli

# 配置文件和训练结果的位置。
PROJECT_ROOT = Path(__file__).resolve().parents[1]
CONFIG_FILE = PROJECT_ROOT / "Assets" / "Training" / "Juggle.yaml"
RESULTS_DIR = PROJECT_ROOT / "Assets" / "Training" / "Models"

# 续训时保留原实验名；新实验需要换名字，并去掉下方的 --resume。"--resume",
RUN_ID = "Juggle_Stage2"


if __name__ == "__main__":
    options = parse_command_line([
        str(CONFIG_FILE),
        "--run-id", RUN_ID,
        "--results-dir", str(RESULTS_DIR),
        
    ])
    run_cli(options)
