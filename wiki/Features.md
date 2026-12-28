# Features

[Guide](README.md) › Features

A feature is a part of your project that you can build, review and release on its own: a banner, the checkout, the sign-in page. Features can have sub-features. They stay for as long as the project does, so you come back to a feature whenever it needs more work.

## Work with features

| To | Do this | Or type |
|---|---|---|
| Go to a feature | Click it | `/cd /Checkout/Payment` |
| Add a feature | Click `main`, then **Sub-feature** | `/cd /; /feature new Checkout` |
| Add a sub-feature | Click the feature, then **Sub-feature** | `/feature new Payment` |
| Rename it | **Rename** or `F2` | `/feature rename Card-payment` |
| Delete it | **Delete** or `Delete` | `/feature delete` |
| See what it's for | Point at its name | `/feature` |

Names can have letters, digits, `-`, `_` and `.`, but no spaces.

**`main` is different.** It's the root of the tree and holds your releases. You can't start a task in it, rename it or delete it.

## Before you delete a feature

Deleting a feature also deletes its sub-features and their tasks. spaice asks first, and names the work that is in no release and no other feature, because that goes too. There is no button to bring a feature back. If it's on GitHub, its branch there stays.

## See what uses what

When one feature uses the code of another, spaice notices as you record your work. Click a feature to see its links:

| Mark | Meaning |
|---|---|
| ↗ | The feature you picked depends on this one |
| ↙ | This one depends on the feature you picked |
| ⇅ | Both |

![The feature tree with Hero picked: arrows mark the features it depends on](../images/feature-uses.png)

This matters when you ship: what a feature depends on [goes along with it](Publishing-and-releasing.md#what-goes-along).

spaice finds these links by reading the code, so it can miss one that isn't visible there, for example a setting in a file that names a class. If you know of such a link, tick both features when you release.

## Which feature is in my folder?

Your project's folder shows one feature at a time, marked **in folder**. spaice switches it when you send a prompt in another feature. While a feature is in the folder, the folder has only that feature's work, on top of the original code and its parent's. So a feature that uses another may not build on its own. That's expected: the pieces come together in a release.

## Look at a few days only

Under the tree is the **Period** slider, with a bar for each day's activity. Drag its ends to see only the work of those days. Tasks outside it turn grey, and changes outside it are hidden. **All time** shows everything again.

In the chat: `/period 7d`, `/period yesterday`, `/period 18 Dec..20 Dec`, or `/period all`.
