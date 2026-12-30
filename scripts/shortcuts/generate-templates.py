#!/usr/bin/env python3
"""Generate and validate unsigned LifeUp iPhone Shortcuts plist templates.

Outputs reproducible binary plist `.unsigned.shortcut` files into
`web/public/shortcuts/`. Templates contain no real domains, secrets,
tokens, or personal information; users fill in Base URL and
X-Ingest-Token via Shortcuts import questions and sign locally on macOS.

OCR parameter compatibility:
- Default (`--ocr-param WFImage`): targets `WFWorkflowClientVersion` 2605.0.5
  (iOS 15-18 compatible legacy parameter key, exactly one image parameter).
- Optional (`--ocr-param imageFile`): targets OS 27+ / ToolKit v78 schema.
"""

from __future__ import annotations

import argparse
import pathlib
import plistlib
import re
import uuid

NAMESPACE = uuid.UUID("6f7a4b7d-8f8b-4a51-9f31-1f83a9a1b0d0")
REPO_ROOT = pathlib.Path(__file__).resolve().parents[2]
OUTPUT_DIR = REPO_ROOT / "web" / "public" / "shortcuts"
FORBIDDEN_ACTIONS = {
    "is.workflow.actions.savetocameraroll",
    "is.workflow.actions.uuid",
}
READY_SCOPED_KEYS = {"previewToken", "requestId", "categories", "candidate", "category"}


def stable_uuid(label: str) -> str:
    return str(uuid.uuid5(NAMESPACE, label)).upper()


def action_output_attachment(output_uuid: str, output_name: str) -> dict:
    return {
        "Value": {
            "OutputName": output_name,
            "OutputUUID": output_uuid,
            "Type": "ActionOutput",
        },
        "WFSerializationType": "WFTextTokenAttachment",
    }


def variable_attachment(var_name: str) -> dict:
    return {
        "Value": {
            "Type": "Variable",
            "VariableName": var_name,
        },
        "WFSerializationType": "WFTextTokenAttachment",
    }


def extension_input_attachment() -> dict:
    return {
        "Value": {
            "Type": "ExtensionInput",
        },
        "WFSerializationType": "WFTextTokenAttachment",
    }


def token_string(parts: list[str | dict]) -> dict:
    """Build a WFTextTokenString from literal strings and attachment dicts."""
    text_chunks: list[str] = []
    attachments: dict[str, dict] = {}
    cursor = 0
    for part in parts:
        if isinstance(part, str):
            text_chunks.append(part)
            cursor += len(part)
        else:
            text_chunks.append("\ufffc")
            attachments[f"{{{cursor}, 1}}"] = part["Value"]
            cursor += 1

    value: dict = {"string": "".join(text_chunks)}
    if attachments:
        value["attachmentsByRange"] = attachments
    return {
        "Value": value,
        "WFSerializationType": "WFTextTokenString",
    }


def dict_field_value(items: list[tuple[str, str | dict]]) -> dict:
    entries = []
    for key, val in items:
        wf_value = token_string([val]) if isinstance(val, str) else val
        entries.append(
            {
                "WFItemType": 0,
                "WFKey": token_string([key]),
                "WFValue": wf_value,
            }
        )
    return {
        "Value": {"WFDictionaryFieldValueItems": entries},
        "WFSerializationType": "WFDictionaryFieldValue",
    }


def conditional_input(attachment: dict) -> dict:
    return {
        "Type": "Variable",
        "Variable": attachment,
    }


def action_gettext(uid: str, text: str | dict = "") -> dict:
    return {
        "WFWorkflowActionIdentifier": "is.workflow.actions.gettext",
        "WFWorkflowActionParameters": {
            "UUID": uid,
            "WFTextActionText": text,
        },
    }


def action_set_variable(var_name: str, input_attachment: dict) -> dict:
    return {
        "WFWorkflowActionIdentifier": "is.workflow.actions.setvariable",
        "WFWorkflowActionParameters": {
            "WFInput": input_attachment,
            "WFVariableName": var_name,
        },
    }


def action_post_json(
    uid: str,
    url_token: dict,
    json_items: list[tuple[str, dict]],
) -> dict:
    headers = dict_field_value(
        [
            ("Content-Type", "application/json"),
            ("X-Ingest-Token", token_string([variable_attachment("IngestToken")])),
        ]
    )
    return {
        "WFWorkflowActionIdentifier": "is.workflow.actions.downloadurl",
        "WFWorkflowActionParameters": {
            "ShowHeaders": True,
            "UUID": uid,
            "WFHTTPBodyType": "JSON",
            "WFHTTPHeaders": headers,
            "WFHTTPMethod": "POST",
            "WFJSONValues": dict_field_value(json_items),
            "WFURL": url_token,
        },
    }


def action_detect_dict(uid: str, input_attachment: dict) -> dict:
    return {
        "WFWorkflowActionIdentifier": "is.workflow.actions.detect.dictionary",
        "WFWorkflowActionParameters": {
            "UUID": uid,
            "WFInput": input_attachment,
        },
    }


def action_get_dict_value(uid: str, input_attachment: dict, key: str) -> dict:
    return {
        "WFWorkflowActionIdentifier": "is.workflow.actions.getvalueforkey",
        "WFWorkflowActionParameters": {
            "UUID": uid,
            "WFDictionaryKey": key,
            "WFGetDictionaryValueType": "Value",
            "WFInput": input_attachment,
        },
    }


def action_show_result(uid: str, text_token: dict) -> dict:
    return {
        "WFWorkflowActionIdentifier": "is.workflow.actions.showresult",
        "WFWorkflowActionParameters": {
            "Text": text_token,
            "UUID": uid,
        },
    }


def action_if_start(
    group_id: str,
    input_attachment: dict,
    condition: int,
) -> dict:
    params: dict = {
        "GroupingIdentifier": group_id,
        "WFCondition": condition,
        "WFControlFlowMode": 0,
        "WFInput": conditional_input(input_attachment),
    }
    return {
        "WFWorkflowActionIdentifier": "is.workflow.actions.conditional",
        "WFWorkflowActionParameters": params,
    }


def exact_text_guard(group_id: str, source: dict, literal: str) -> list[dict]:
    # iOS can import a dictionary value as an untyped If input and drop the
    # comparison operand. Match explicit text, then test only for a result.
    text_id = stable_uuid(f"{group_id}.text")
    match_id = stable_uuid(f"{group_id}.match")
    return [
        action_gettext(text_id, token_string([source])),
        {
            "WFWorkflowActionIdentifier": "is.workflow.actions.text.match",
            "WFWorkflowActionParameters": {
                "UUID": match_id,
                "WFInput": action_output_attachment(text_id, "Text"),
                "WFMatchTextPattern": rf"\A{re.escape(literal)}\z",
                "WFMatchTextCaseSensitive": True,
            },
        },
        action_if_start(group_id, action_output_attachment(match_id, "Matches"), 100),
    ]


def action_if_else(group_id: str) -> dict:
    return {
        "WFWorkflowActionIdentifier": "is.workflow.actions.conditional",
        "WFWorkflowActionParameters": {
            "GroupingIdentifier": group_id,
            "WFControlFlowMode": 1,
        },
    }


def action_if_end(group_id: str, uid: str) -> dict:
    return {
        "WFWorkflowActionIdentifier": "is.workflow.actions.conditional",
        "WFWorkflowActionParameters": {
            "GroupingIdentifier": group_id,
            "UUID": uid,
            "WFControlFlowMode": 2,
        },
    }


def action_menu_start(group_id: str, items: list[str], prompt_token: dict) -> dict:
    return {
        "WFWorkflowActionIdentifier": "is.workflow.actions.choosefrommenu",
        "WFWorkflowActionParameters": {
            "GroupingIdentifier": group_id,
            "WFControlFlowMode": 0,
            "WFMenuItems": items,
            "WFMenuPrompt": prompt_token,
        },
    }


def action_menu_case(group_id: str, title: str) -> dict:
    return {
        "WFWorkflowActionIdentifier": "is.workflow.actions.choosefrommenu",
        "WFWorkflowActionParameters": {
            "GroupingIdentifier": group_id,
            "WFControlFlowMode": 1,
            "WFMenuItemTitle": title,
        },
    }


def action_menu_end(group_id: str, uid: str) -> dict:
    return {
        "WFWorkflowActionIdentifier": "is.workflow.actions.choosefrommenu",
        "WFWorkflowActionParameters": {
            "GroupingIdentifier": group_id,
            "UUID": uid,
            "WFControlFlowMode": 2,
        },
    }


def append_api_feedback_actions(
    actions: list[dict],
    prefix: str,
    raw_resp_att: dict,
    dict_att: dict,
    fallback_text: str,
) -> None:
    """Display API response cleanly: message -> detail -> errors -> title -> raw body -> fallback."""
    msg_id = stable_uuid(f"{prefix}.msg")
    msg_group = stable_uuid(f"{prefix}.if_msg")
    msg_end = stable_uuid(f"{prefix}.if_msg_end")
    detail_id = stable_uuid(f"{prefix}.detail")
    detail_group = stable_uuid(f"{prefix}.if_detail")
    detail_end = stable_uuid(f"{prefix}.if_detail_end")
    errors_id = stable_uuid(f"{prefix}.errors")
    errors_group = stable_uuid(f"{prefix}.if_errors")
    errors_end = stable_uuid(f"{prefix}.if_errors_end")
    title_id = stable_uuid(f"{prefix}.title")
    title_group = stable_uuid(f"{prefix}.if_title")
    title_end = stable_uuid(f"{prefix}.if_title_end")
    raw_group = stable_uuid(f"{prefix}.if_raw")
    raw_end = stable_uuid(f"{prefix}.if_raw_end")

    msg_att = action_output_attachment(msg_id, "Dictionary Value")
    detail_att = action_output_attachment(detail_id, "Dictionary Value")
    errors_att = action_output_attachment(errors_id, "Dictionary Value")
    title_att = action_output_attachment(title_id, "Dictionary Value")

    actions.extend(
        [
            action_get_dict_value(msg_id, dict_att, "message"),
            action_if_start(msg_group, msg_att, 100),
            action_show_result(stable_uuid(f"{prefix}.show_msg"), token_string([msg_att])),
            action_if_else(msg_group),
            action_get_dict_value(detail_id, dict_att, "detail"),
            action_if_start(detail_group, detail_att, 100),
            action_show_result(stable_uuid(f"{prefix}.show_detail"), token_string([detail_att])),
            action_if_else(detail_group),
            action_get_dict_value(errors_id, dict_att, "errors"),
            action_if_start(errors_group, errors_att, 100),
            action_show_result(stable_uuid(f"{prefix}.show_errors"), token_string([errors_att])),
            action_if_else(errors_group),
            action_get_dict_value(title_id, dict_att, "title"),
            action_if_start(title_group, title_att, 100),
            action_show_result(stable_uuid(f"{prefix}.show_title"), token_string([title_att])),
            action_if_else(title_group),
            action_if_start(raw_group, raw_resp_att, 100),
            action_show_result(stable_uuid(f"{prefix}.show_raw"), token_string([raw_resp_att])),
            action_if_else(raw_group),
            action_show_result(stable_uuid(f"{prefix}.show_fallback"), token_string([fallback_text])),
            action_if_end(raw_group, raw_end),
            action_if_end(title_group, title_end),
            action_if_end(errors_group, errors_end),
            action_if_end(detail_group, detail_end),
            action_if_end(msg_group, msg_end),
        ]
    )


def base_workflow(actions: list[dict], color: int, glyph: int) -> dict:
    return {
        "WFQuickActionSurfaces": [],
        "WFWorkflowActions": actions,
        "WFWorkflowClientVersion": "2605.0.5",
        "WFWorkflowHasOutputFallback": False,
        "WFWorkflowHasShortcutInputVariables": True,
        "WFWorkflowIcon": {
            "WFWorkflowIconGlyphNumber": glyph,
            "WFWorkflowIconStartColor": color,
        },
        "WFWorkflowImportQuestions": [
            {
                "ActionIndex": 0,
                "Category": "Parameter",
                "DefaultValue": "",
                "ParameterKey": "WFTextActionText",
                "Text": "请填写 LifeUp 服务地址（例如 https://你的服务域名，不要带结尾斜杠）。",
            },
            {
                "ActionIndex": 2,
                "Category": "Parameter",
                "DefaultValue": "",
                "ParameterKey": "WFTextActionText",
                "Text": "请填写服务端配置的独立令牌（X-Ingest-Token / QuickEntry__IngestToken）。",
            },
        ],
        "WFWorkflowInputContentItemClasses": [
            "WFDictionaryContentItem",
            "WFStringContentItem",
        ],
        "WFWorkflowMinimumClientVersion": 900,
        "WFWorkflowMinimumClientVersionString": "900",
        "WFWorkflowOutputContentItemClasses": [],
        "WFWorkflowTypes": [],
    }


def build_screenshot_shortcut(ocr_param: str = "WFImage") -> dict:
    """敲背面截屏即时记：截屏不存相册 -> 本地 OCR -> 仅 ready 读取 candidate -> 确认/改分类/取消 -> 提交。"""
    p = "screenshot"
    base_url_id = stable_uuid(f"{p}.base_url")
    token_id = stable_uuid(f"{p}.token")
    shot_id = stable_uuid(f"{p}.take_screenshot")
    ocr_id = stable_uuid(f"{p}.extract_text")
    has_text_group = stable_uuid(f"{p}.if_has_text")
    has_text_end = stable_uuid(f"{p}.if_has_text_end")
    parse_resp_id = stable_uuid(f"{p}.parse_resp")
    parse_dict_id = stable_uuid(f"{p}.parse_dict")
    status_id = stable_uuid(f"{p}.status")
    msg_id = stable_uuid(f"{p}.message")
    preview_token_id = stable_uuid(f"{p}.preview_token")
    req_id = stable_uuid(f"{p}.request_id")
    categories_id = stable_uuid(f"{p}.categories")
    candidate_id = stable_uuid(f"{p}.candidate")
    candidate_cat_id = stable_uuid(f"{p}.candidate_category")
    is_ready_group = stable_uuid(f"{p}.if_ready")
    is_ready_end = stable_uuid(f"{p}.if_ready_end")
    menu_group = stable_uuid(f"{p}.menu")
    menu_end = stable_uuid(f"{p}.menu_end")
    commit1_resp_id = stable_uuid(f"{p}.commit1_resp")
    commit1_dict_id = stable_uuid(f"{p}.commit1_dict")
    pick_cat_id = stable_uuid(f"{p}.pick_category")
    has_pick_group = stable_uuid(f"{p}.if_picked_category")
    has_pick_end = stable_uuid(f"{p}.if_picked_category_end")
    commit2_resp_id = stable_uuid(f"{p}.commit2_resp")
    commit2_dict_id = stable_uuid(f"{p}.commit2_dict")
    cancel_pick_show_id = stable_uuid(f"{p}.cancel_pick_show")
    cancel_show_id = stable_uuid(f"{p}.cancel_show")
    empty_ocr_show_id = stable_uuid(f"{p}.empty_ocr_show")

    parse_resp_att = action_output_attachment(parse_resp_id, "Contents of URL")
    parse_dict_att = action_output_attachment(parse_dict_id, "Dictionary")
    commit_url = token_string([variable_attachment("BaseUrl"), "/api/ingest/quick-entry/commit"])
    parse_url = token_string([variable_attachment("BaseUrl"), "/api/ingest/quick-entry/parse"])
    commit1_resp_att = action_output_attachment(commit1_resp_id, "Contents of URL")
    commit1_dict_att = action_output_attachment(commit1_dict_id, "Dictionary")
    commit2_resp_att = action_output_attachment(commit2_resp_id, "Contents of URL")
    commit2_dict_att = action_output_attachment(commit2_dict_id, "Dictionary")
    pick_cat_att = action_output_attachment(pick_cat_id, "Chosen Item")

    actions: list[dict] = [
        # 0-3: Import Question placeholders
        action_gettext(base_url_id, ""),
        action_set_variable("BaseUrl", action_output_attachment(base_url_id, "Text")),
        action_gettext(token_id, ""),
        action_set_variable("IngestToken", action_output_attachment(token_id, "Text")),
        # 4-5: Screenshot (not saved to Photos) -> On-device OCR (single image parameter)
        {
            "WFWorkflowActionIdentifier": "is.workflow.actions.takescreenshot",
            "WFWorkflowActionParameters": {
                "UUID": shot_id,
                "WFTakeScreenshotActionType": "Full Screen",
            },
        },
        {
            "WFWorkflowActionIdentifier": "is.workflow.actions.extracttextfromimage",
            "WFWorkflowActionParameters": {
                "UUID": ocr_id,
                ocr_param: action_output_attachment(shot_id, "Screenshot"),
            },
        },
        # 6: If OCR text has any value (WFCondition = 100)
        action_if_start(has_text_group, action_output_attachment(ocr_id, "Text from Image"), 100),
        action_post_json(
            parse_resp_id,
            parse_url,
            [("ocrText", token_string([action_output_attachment(ocr_id, "Text from Image")]))],
        ),
        action_detect_dict(parse_dict_id, parse_resp_att),
        action_get_dict_value(status_id, parse_dict_att, "status"),
        # Only read previewToken / requestId / categories / candidate when status == "ready".
        *exact_text_guard(is_ready_group, action_output_attachment(status_id, "Dictionary Value"), "ready"),
        action_get_dict_value(msg_id, parse_dict_att, "message"),
        action_get_dict_value(preview_token_id, parse_dict_att, "previewToken"),
        action_get_dict_value(req_id, parse_dict_att, "requestId"),
        action_get_dict_value(categories_id, parse_dict_att, "categories"),
        action_get_dict_value(candidate_id, parse_dict_att, "candidate"),
        action_get_dict_value(
            candidate_cat_id,
            action_output_attachment(candidate_id, "Dictionary Value"),
            "category",
        ),
        action_menu_start(
            menu_group,
            ["确认记账", "修改分类后记账", "取消"],
            token_string([action_output_attachment(msg_id, "Dictionary Value")]),
        ),
        # Menu case 1: 确认记账
        action_menu_case(menu_group, "确认记账"),
        action_post_json(
            commit1_resp_id,
            commit_url,
            [
                ("previewToken", token_string([action_output_attachment(preview_token_id, "Dictionary Value")])),
                ("requestId", token_string([action_output_attachment(req_id, "Dictionary Value")])),
                ("category", token_string([action_output_attachment(candidate_cat_id, "Dictionary Value")])),
            ],
        ),
        action_detect_dict(commit1_dict_id, commit1_resp_att),
    ]
    append_api_feedback_actions(
        actions,
        f"{p}.commit1_fb",
        commit1_resp_att,
        commit1_dict_att,
        "提交失败，请检查网络、服务地址或令牌后重试。",
    )

    actions.extend(
        [
            # Menu case 2: 修改分类后记账（选择为空/取消时不提交）
            action_menu_case(menu_group, "修改分类后记账"),
            {
                "WFWorkflowActionIdentifier": "is.workflow.actions.choosefromlist",
                "WFWorkflowActionParameters": {
                    "UUID": pick_cat_id,
                    "WFChooseFromListActionPrompt": "请选择二级分类",
                    "WFChooseFromListActionSelectMultiple": False,
                    "WFInput": action_output_attachment(categories_id, "Dictionary Value"),
                },
            },
            action_if_start(has_pick_group, pick_cat_att, 100),
            action_post_json(
                commit2_resp_id,
                commit_url,
                [
                    ("previewToken", token_string([action_output_attachment(preview_token_id, "Dictionary Value")])),
                    ("requestId", token_string([action_output_attachment(req_id, "Dictionary Value")])),
                    ("category", token_string([pick_cat_att])),
                ],
            ),
            action_detect_dict(commit2_dict_id, commit2_resp_att),
        ]
    )
    append_api_feedback_actions(
        actions,
        f"{p}.commit2_fb",
        commit2_resp_att,
        commit2_dict_att,
        "提交失败，请检查网络、服务地址或令牌后重试。",
    )
    actions.extend(
        [
            action_if_else(has_pick_group),
            action_show_result(cancel_pick_show_id, token_string(["已取消记账。"])),
            action_if_end(has_pick_group, has_pick_end),
            # Menu case 3: 取消
            action_menu_case(menu_group, "取消"),
            action_show_result(cancel_show_id, token_string(["已取消记账。"])),
            action_menu_end(menu_group, menu_end),
            # Else (blocked / duplicate / skipped / HTTP 4xx/5xx error)
            action_if_else(is_ready_group),
        ]
    )
    append_api_feedback_actions(
        actions,
        f"{p}.parse_fb",
        parse_resp_att,
        parse_dict_att,
        "识别请求失败，请检查服务地址、令牌与网络状态。",
    )
    actions.extend(
        [
            action_if_end(is_ready_group, is_ready_end),
            # Else (empty OCR text)
            action_if_else(has_text_group),
            action_show_result(empty_ocr_show_id, token_string(["未识别到文字，已跳过。"])),
            action_if_end(has_text_group, has_text_end),
        ]
    )

    return base_workflow(actions, color=431817727, glyph=59511)


def build_apple_pay_shortcut() -> dict:
    """Apple Pay 自动直记：读取 amount / merchant 与可选 requestId / transactionId；缺失跳过；失败重试复用同一 ID。"""
    p = "apple_pay"
    base_url_id = stable_uuid(f"{p}.base_url")
    token_id = stable_uuid(f"{p}.token")
    input_dict_id = stable_uuid(f"{p}.input_dict")
    amount_id = stable_uuid(f"{p}.amount")
    merchant_id = stable_uuid(f"{p}.merchant")
    in_req_id = stable_uuid(f"{p}.input_request_id")
    in_tx_id = stable_uuid(f"{p}.input_tx_id")
    has_amount_group = stable_uuid(f"{p}.if_amount")
    has_amount_end = stable_uuid(f"{p}.if_amount_end")
    has_merchant_group = stable_uuid(f"{p}.if_merchant")
    has_merchant_end = stable_uuid(f"{p}.if_merchant_end")
    has_req_group = stable_uuid(f"{p}.if_has_req")
    has_req_end = stable_uuid(f"{p}.if_has_req_end")
    has_tx_group = stable_uuid(f"{p}.if_has_tx")
    has_tx_end = stable_uuid(f"{p}.if_has_tx_end")
    date_id = stable_uuid(f"{p}.current_date")
    fmt_date_id = stable_uuid(f"{p}.formatted_date")
    rand_id = stable_uuid(f"{p}.random_number")
    seed_id = stable_uuid(f"{p}.id_seed")
    hash_id = stable_uuid(f"{p}.id_hash")
    post_resp_id = stable_uuid(f"{p}.post_resp")
    post_dict_id = stable_uuid(f"{p}.post_dict")
    post_detail_id = stable_uuid(f"{p}.post_detail")
    post_errors_id = stable_uuid(f"{p}.post_errors")
    post_status_id = stable_uuid(f"{p}.post_status")
    has_detail_group = stable_uuid(f"{p}.if_post_detail")
    has_detail_end = stable_uuid(f"{p}.if_post_detail_end")
    has_errors_group = stable_uuid(f"{p}.if_post_errors")
    has_errors_end = stable_uuid(f"{p}.if_post_errors_end")
    has_status_group = stable_uuid(f"{p}.if_post_status")
    has_status_end = stable_uuid(f"{p}.if_post_status_end")
    need_retry_id = stable_uuid(f"{p}.need_retry_text")
    no_retry_id = stable_uuid(f"{p}.no_retry_text")
    need_retry_group = stable_uuid(f"{p}.if_need_retry")
    need_retry_end = stable_uuid(f"{p}.if_need_retry_end")
    retry_menu_group = stable_uuid(f"{p}.retry_menu")
    retry_menu_end = stable_uuid(f"{p}.retry_menu_end")
    retry_resp_id = stable_uuid(f"{p}.retry_resp")
    retry_dict_id = stable_uuid(f"{p}.retry_dict")
    cancel_retry_show_id = stable_uuid(f"{p}.cancel_retry")
    show_miss_merchant_id = stable_uuid(f"{p}.show_miss_merchant")
    show_miss_amount_id = stable_uuid(f"{p}.show_miss_amount")

    input_dict_att = action_output_attachment(input_dict_id, "Dictionary")
    amount_att = action_output_attachment(amount_id, "Dictionary Value")
    merchant_att = action_output_attachment(merchant_id, "Dictionary Value")
    in_req_att = action_output_attachment(in_req_id, "Dictionary Value")
    in_tx_att = action_output_attachment(in_tx_id, "Dictionary Value")
    ingest_url = token_string([variable_attachment("BaseUrl"), "/api/ingest/quick-entry"])
    post_resp_att = action_output_attachment(post_resp_id, "Contents of URL")
    post_dict_att = action_output_attachment(post_dict_id, "Dictionary")
    post_detail_att = action_output_attachment(post_detail_id, "Dictionary Value")
    post_errors_att = action_output_attachment(post_errors_id, "Dictionary Value")
    post_status_att = action_output_attachment(post_status_id, "Dictionary Value")
    retry_resp_att = action_output_attachment(retry_resp_id, "Contents of URL")
    retry_dict_att = action_output_attachment(retry_dict_id, "Dictionary")

    actions: list[dict] = [
        # 0-3: Import Question placeholders
        action_gettext(base_url_id, ""),
        action_set_variable("BaseUrl", action_output_attachment(base_url_id, "Text")),
        action_gettext(token_id, ""),
        action_set_variable("IngestToken", action_output_attachment(token_id, "Text")),
        # 4-8: Read transaction dictionary { amount, merchant, requestId?, transactionId? }
        action_detect_dict(input_dict_id, extension_input_attachment()),
        action_get_dict_value(amount_id, input_dict_att, "amount"),
        action_get_dict_value(merchant_id, input_dict_att, "merchant"),
        action_get_dict_value(in_req_id, input_dict_att, "requestId"),
        action_get_dict_value(in_tx_id, input_dict_att, "transactionId"),
        # 9: Verify amount & merchant exist before generating requestId or posting
        action_if_start(has_amount_group, amount_att, 100),
        action_if_start(has_merchant_group, merchant_att, 100),
        # Prefer supplied requestId -> transactionId -> per-run SHA256 built from native actions
        action_if_start(has_req_group, in_req_att, 100),
        action_set_variable("RequestId", in_req_att),
        action_if_else(has_req_group),
        action_if_start(has_tx_group, in_tx_att, 100),
        action_set_variable("RequestId", in_tx_att),
        action_if_else(has_tx_group),
        {
            "WFWorkflowActionIdentifier": "is.workflow.actions.date",
            "WFWorkflowActionParameters": {
                "UUID": date_id,
                "WFDateActionMode": "Current Date",
            },
        },
        {
            "WFWorkflowActionIdentifier": "is.workflow.actions.format.date",
            "WFWorkflowActionParameters": {
                "UUID": fmt_date_id,
                "WFDate": action_output_attachment(date_id, "Date"),
                "WFDateFormat": "Custom",
                "WFDateFormatString": "yyyy-MM-dd'T'HH:mm:ss",
                "WFDateFormatStyle": "Custom",
            },
        },
        {
            "WFWorkflowActionIdentifier": "is.workflow.actions.number.random",
            "WFWorkflowActionParameters": {
                "UUID": rand_id,
                "WFRandomNumberMaximum": 999999999,
                "WFRandomNumberMinimum": 100000000,
            },
        },
        action_gettext(
            seed_id,
            token_string(
                [
                    action_output_attachment(fmt_date_id, "Formatted Date"),
                    "|",
                    amount_att,
                    "|",
                    merchant_att,
                    "|",
                    action_output_attachment(rand_id, "Random Number"),
                ]
            ),
        ),
        {
            "WFWorkflowActionIdentifier": "is.workflow.actions.hash",
            "WFWorkflowActionParameters": {
                "UUID": hash_id,
                "WFHashType": "SHA256",
                "WFInput": action_output_attachment(seed_id, "Text"),
            },
        },
        action_set_variable("RequestId", action_output_attachment(hash_id, "Hash")),
        action_if_end(has_tx_group, has_tx_end),
        action_if_end(has_req_group, has_req_end),
        action_post_json(
            post_resp_id,
            ingest_url,
            [
                ("amount", token_string([amount_att])),
                ("merchant", token_string([merchant_att])),
                ("requestId", token_string([variable_attachment("RequestId")])),
            ],
        ),
        action_detect_dict(post_dict_id, post_resp_att),
    ]
    append_api_feedback_actions(
        actions,
        f"{p}.post_fb",
        post_resp_att,
        post_dict_att,
        "请求失败，请检查服务地址、令牌与网络状态。",
    )
    actions.extend(
        [
            # Detect ProblemDetails / ValidationProblemDetails / non-JSON error once, then offer a single retry menu.
            action_gettext(need_retry_id, "1"),
            action_set_variable("NeedRetry", action_output_attachment(need_retry_id, "Text")),
            action_get_dict_value(post_detail_id, post_dict_att, "detail"),
            action_if_start(has_detail_group, post_detail_att, 100),
            action_if_else(has_detail_group),
            action_get_dict_value(post_errors_id, post_dict_att, "errors"),
            action_if_start(has_errors_group, post_errors_att, 100),
            action_if_else(has_errors_group),
            action_get_dict_value(post_status_id, post_dict_att, "status"),
            action_if_start(has_status_group, post_status_att, 100),
            action_gettext(no_retry_id, "0"),
            action_set_variable("NeedRetry", action_output_attachment(no_retry_id, "Text")),
            action_if_else(has_status_group),
            action_if_end(has_status_group, has_status_end),
            action_if_end(has_errors_group, has_errors_end),
            action_if_end(has_detail_group, has_detail_end),
            *exact_text_guard(need_retry_group, variable_attachment("NeedRetry"), "1"),
            action_menu_start(
                retry_menu_group,
                ["重试（复用同一请求ID）", "取消"],
                token_string(["请求未完成，是否复用同一请求ID重试？"]),
            ),
            action_menu_case(retry_menu_group, "重试（复用同一请求ID）"),
            action_post_json(
                retry_resp_id,
                ingest_url,
                [
                    ("amount", token_string([amount_att])),
                    ("merchant", token_string([merchant_att])),
                    ("requestId", token_string([variable_attachment("RequestId")])),
                ],
            ),
            action_detect_dict(retry_dict_id, retry_resp_att),
        ]
    )
    append_api_feedback_actions(
        actions,
        f"{p}.retry_fb",
        retry_resp_att,
        retry_dict_att,
        "重试失败，请检查服务地址、令牌与网络状态。",
    )
    actions.extend(
        [
            action_menu_case(retry_menu_group, "取消"),
            action_show_result(cancel_retry_show_id, token_string(["已取消重试。"])),
            action_menu_end(retry_menu_group, retry_menu_end),
            action_if_end(need_retry_group, need_retry_end),
            action_if_else(has_merchant_group),
            action_show_result(show_miss_merchant_id, token_string(["Apple Pay 缺少商户信息，已跳过。"])),
            action_if_end(has_merchant_group, has_merchant_end),
            action_if_else(has_amount_group),
            action_show_result(show_miss_amount_id, token_string(["Apple Pay 缺少交易金额，已跳过。"])),
            action_if_end(has_amount_group, has_amount_end),
        ]
    )

    return base_workflow(actions, color=4282601983, glyph=59722)


def collect_output_uuids(obj: object) -> list[str]:
    found: list[str] = []
    if isinstance(obj, dict):
        if "OutputUUID" in obj and isinstance(obj["OutputUUID"], str):
            found.append(obj["OutputUUID"])
        for value in obj.values():
            found.extend(collect_output_uuids(value))
    elif isinstance(obj, list):
        for item in obj:
            found.extend(collect_output_uuids(item))
    return found


def validate_workflow(name: str, workflow: dict, expected_ocr_param: str) -> None:
    actions = workflow["WFWorkflowActions"]
    seen_uuids: set[str] = set()
    stack: list[tuple[str, str, list[str], list[str]]] = []
    screenshot = name == "screenshot"
    guard_id = stable_uuid("screenshot.if_ready" if screenshot else "apple_pay.if_need_retry")
    guard_source = (action_output_attachment(stable_uuid("screenshot.status"), "Dictionary Value")
                    if screenshot else variable_attachment("NeedRetry"))
    guard_checked = False
    ready_depth = 0
    ready_group_id: str | None = None
    pick_guard_depth = 0
    pick_guard_id: str | None = None
    apple_pay_request_id_posts = 0

    for idx, action in enumerate(actions):
        ident = action["WFWorkflowActionIdentifier"]
        params = action.get("WFWorkflowActionParameters", {})
        assert ident not in FORBIDDEN_ACTIONS, f"{name}[{idx}] uses forbidden action {ident}"

        for ref in collect_output_uuids(params):
            assert ref in seen_uuids, f"{name}[{idx}] forward/missing OutputUUID {ref}"

        uid = params.get("UUID")
        if uid is not None:
            assert uid not in seen_uuids, f"{name}[{idx}] duplicate UUID {uid}"
            seen_uuids.add(uid)

        if ident == "is.workflow.actions.extracttextfromimage":
            image_keys = [key for key in ("WFImage", "imageFile", "WFInput") if key in params]
            assert image_keys == [expected_ocr_param], f"{name}[{idx}] OCR keys mismatch: {image_keys}"

        if ident == "is.workflow.actions.downloadurl" and name == "apple-pay":
            items = params["WFJSONValues"]["Value"]["WFDictionaryFieldValueItems"]
            keys = {item["WFKey"]["Value"]["string"]: item["WFValue"] for item in items}
            assert "requestId" in keys, f"{name}[{idx}] missing requestId field in POST"
            attachments = keys["requestId"]["Value"].get("attachmentsByRange", {})
            assert any(v.get("VariableName") == "RequestId" for v in attachments.values()), (
                f"{name}[{idx}] must reuse RequestId variable"
            )
            apple_pay_request_id_posts += 1

        if ident == "is.workflow.actions.getvalueforkey" and name == "screenshot":
            key = params.get("WFDictionaryKey")
            if key in READY_SCOPED_KEYS:
                assert ready_depth == 1, f"{name}[{idx}] reads '{key}' outside status=='ready' branch"

        if ident == "is.workflow.actions.downloadurl" and name == "screenshot":
            url_str = params["WFURL"]["Value"]["string"]
            if "/commit" in url_str:
                items = params["WFJSONValues"]["Value"]["WFDictionaryFieldValueItems"]
                keys = {item["WFKey"]["Value"]["string"]: item["WFValue"] for item in items}
                assert "requestId" in keys and "previewToken" in keys
                if any(v.get("OutputName") == "Chosen Item" for v in keys["category"]["Value"].get("attachmentsByRange", {}).values()):
                    assert pick_guard_depth == 1, f"{name}[{idx}] category-change commit must be guarded by Chosen Item check"

        if ident in ("is.workflow.actions.conditional", "is.workflow.actions.choosefrommenu"):
            gid = params["GroupingIdentifier"]
            mode = params["WFControlFlowMode"]
            if mode == 0:
                menu_items = list(params.get("WFMenuItems", [])) if ident == "is.workflow.actions.choosefrommenu" else []
                stack.append((ident, gid, menu_items, []))
                if ident == "is.workflow.actions.conditional":
                    assert params["WFCondition"] == 100 and "WFConditionalActionString" not in params
                if gid == guard_id:
                    text, match = actions[idx - 2:idx]
                    assert text["WFWorkflowActionIdentifier"] == "is.workflow.actions.gettext"
                    text_params = text["WFWorkflowActionParameters"]
                    assert text_params["WFTextActionText"] == token_string([guard_source])
                    assert match["WFWorkflowActionIdentifier"] == "is.workflow.actions.text.match"
                    match_params = match["WFWorkflowActionParameters"]
                    assert match_params["WFInput"] == action_output_attachment(text_params["UUID"], "Text")
                    assert match_params["WFMatchTextPattern"] == (r"\Aready\z" if screenshot else r"\A1\z")
                    assert match_params["WFMatchTextCaseSensitive"] is True
                    assert params["WFInput"] == conditional_input(action_output_attachment(match_params["UUID"], "Matches"))
                    guard_checked = True
                if screenshot and gid == guard_id:
                    ready_group_id = gid
                    ready_depth = 1
                if name == "screenshot" and ident == "is.workflow.actions.conditional":
                    att = params.get("WFInput", {}).get("Variable", {}).get("Value", {})
                    if att.get("OutputName") == "Chosen Item":
                        pick_guard_id = gid
                        pick_guard_depth = 1
            elif mode == 1:
                assert stack and stack[-1][0] == ident and stack[-1][1] == gid, f"{name}[{idx}] mismatched branch {gid}"
                if ident == "is.workflow.actions.choosefrommenu":
                    stack[-1][3].append(params["WFMenuItemTitle"])
                if gid == ready_group_id:
                    ready_depth = 0
                if gid == pick_guard_id:
                    pick_guard_depth = 0
            elif mode == 2:
                assert stack and stack[-1][0] == ident and stack[-1][1] == gid, f"{name}[{idx}] mismatched end {gid}"
                _, _, expected_items, seen_items = stack.pop()
                if ident == "is.workflow.actions.choosefrommenu":
                    assert expected_items == seen_items, f"{name}[{idx}] menu mismatch: {expected_items} vs {seen_items}"
                if gid == ready_group_id:
                    ready_group_id = None
                    ready_depth = 0
                if gid == pick_guard_id:
                    pick_guard_id = None
                    pick_guard_depth = 0

    assert guard_checked, f"{name} missing exact text guard"
    assert not stack, f"{name} has unclosed control-flow groups: {stack}"

    for question in workflow["WFWorkflowImportQuestions"]:
        target = actions[question["ActionIndex"]]
        assert target["WFWorkflowActionIdentifier"] == "is.workflow.actions.gettext"
        assert question["DefaultValue"] == ""
        assert target["WFWorkflowActionParameters"]["WFTextActionText"] == ""

    raw_bytes = plistlib.dumps(workflow, fmt=plistlib.FMT_BINARY, sort_keys=True)
    text_dump = repr(workflow)
    assert not re.search(r"https?://(?!你的服务域名)", text_dump), f"{name} contains unexpected URL"
    assert "sk-" not in text_dump and "X-Ingest-Token: " not in text_dump, f"{name} may contain secret"
    if name == "apple-pay":
        assert apple_pay_request_id_posts == 2, f"Expected 1 initial + 1 retry Apple Pay posts, got {apple_pay_request_id_posts}"
    print(f"validated {name}: {len(actions)} actions, {len(seen_uuids)} UUIDs, {len(raw_bytes)} bytes")


def main() -> None:
    parser = argparse.ArgumentParser(description="Generate unsigned LifeUp Shortcuts templates.")
    parser.add_argument(
        "--ocr-param",
        choices=("WFImage", "imageFile"),
        default="WFImage",
        help="Image input key for is.workflow.actions.extracttextfromimage (default: WFImage for 2605.0.5).",
    )
    args = parser.parse_args()

    OUTPUT_DIR.mkdir(parents=True, exist_ok=True)
    targets = {
        "screenshot": (
            "lifeup-screenshot-quick-entry.unsigned.shortcut",
            build_screenshot_shortcut(ocr_param=args.ocr_param),
        ),
        "apple-pay": (
            "lifeup-apple-pay-quick-entry.unsigned.shortcut",
            build_apple_pay_shortcut(),
        ),
    }
    for name, (filename, workflow) in targets.items():
        validate_workflow(name, workflow, args.ocr_param)
        path = OUTPUT_DIR / filename
        with path.open("wb") as handle:
            plistlib.dump(workflow, handle, fmt=plistlib.FMT_BINARY, sort_keys=True)
        print(f"wrote {path} ({path.stat().st_size} bytes)")


if __name__ == "__main__":
    main()
