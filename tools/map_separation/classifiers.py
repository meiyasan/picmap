"""How much of the Gravity Spy class the 50 principal components (and the box) hold, for classifiers stronger
than the linear one the collection's classifier map uses (80.4 %): trained on train + val, scored on test."""
import os
import sys
import time

import numpy as np
from sklearn.ensemble import HistGradientBoostingClassifier
from sklearn.linear_model import LogisticRegression
from sklearn.neural_network import MLPClassifier
from sklearn.preprocessing import StandardScaler

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from score_maps import load  # noqa: E402


def main():
    folder = sys.argv[1]
    d, cls, split, names, splits, pcs, maps = load(folder)
    box = np.load(os.path.join(os.path.dirname(os.path.abspath(__file__)), "box.npy"))
    test = split == splits.index("test")
    for fname, x in (("components", pcs), ("components + box", np.hstack([pcs, box]))):
        x = StandardScaler().fit(x[~test]).transform(x)
        for cname, c in (("linear", LogisticRegression(max_iter=3000)),
                         ("MLP 256-128", MLPClassifier((256, 128), max_iter=400, early_stopping=True, random_state=1)),
                         ("gradient boosting", HistGradientBoostingClassifier(max_iter=300, random_state=1))):
            t0 = time.time()
            c.fit(x[~test], cls[~test])
            acc = (c.predict(x[test]) == cls[test]).mean()
            print("%-18s %-18s test %5.1f %%  (%.0f s)" % (fname, cname, 100 * acc, time.time() - t0), flush=True)


if __name__ == "__main__":
    main()
