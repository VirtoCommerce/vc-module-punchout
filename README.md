# Punchout Module

## Overview

The Punchout module connects Virto Commerce to e-procurement systems such as Coupa, SAP Ariba, and Oracle over the cXML PunchOut protocol. It covers the full punchout cycle:

1. **Setup**: a buyer starts shopping from inside their procurement system and is redirected to the Virto Commerce storefront, already signed in and working in the context of their organization. The module validates the incoming `PunchOutSetupRequest` against shared-secret configurations, maps the procurement-system identity to a platform user, or to an organization whose employees shop under their own accounts, opens a time-limited punchout session, and returns a one-time start page URL. The storefront exchanges that URL for an access token through a dedicated `punchout` OAuth grant.
2. **Requisition return**: when the buyer finishes shopping, the storefront calls the `createPunchoutRequisition` GraphQL mutation. The module builds a cXML `PunchOutOrderMessage` from the cart and returns it with the procurement system's return URL, so the storefront can post it back to the procurement system.
3. **Order**: after the requisition is approved, the procurement system sends a cXML `OrderRequest`. The module authenticates it, checks every line against the requisition it came from (a purchase order may combine items of several punchout sessions), and creates a customer order from the requisition snapshots.

## Key Features

* **cXML PunchOut endpoint**: a single anonymous endpoint (`POST api/punchout/cxml`) accepts cXML documents and always answers with a cXML response. The outcome is carried in the `Status` element, as the protocol requires.
* **PunchOutSetupRequest support**: parses `Header/From`, `Header/To`, `Header/Sender`, `BuyerCookie`, `BrowserFormPost`, `Contact`, and `Extrinsic` elements. Request types without a registered handler return cXML status `450 Not Implemented`.
* **PunchOutOrderMessage support**: the `createPunchoutRequisition` mutation turns the items selected for checkout in the buyer's cart into a `PunchOutOrderMessage`. Each session can return a requisition only once, and every message sent to the buyer is stored.
* **OrderRequest support**: accepts `new` orders, checks every line against the snapshot of the requisition it was returned in (SKU, quantity, unit price, currency), tracks which purchase order orders each requisition item, applies the `ShipTo` and `BillTo` addresses and the configured default shipping and payment methods, and creates a customer order with the buyer's `orderID` as the purchase order number. `update` orders change the quantities, add and remove lines, and replace the addresses of that customer order. `delete` orders cancel that customer order.
* **Idempotent order processing**: every authenticated `OrderRequest` is stored with its outcome. A document resent with the same `payloadID`, or the same purchase order resent with a new `payloadID`, returns the stored result instead of creating a second order. Concurrent duplicates are rejected by a unique index.
* **Shared-secret authentication**: the sender's `SharedSecret` is compared against every configured integration in constant time, with an optional check of the sender domain.
* **Return URL allow list**: restricts the `BrowserFormPost` URL to exact URLs or `*`-suffixed prefixes for each integration.
* **User mapping**: links an external identity from `Header/Sender/Credential/Identity` to a platform customer account. Mappings are managed from the contact details blade in the admin.
* **Organization mapping**: links an external identity to an organization instead of a single account, for procurement systems such as Coupa that send one `Sender` identity for all their users. The end user is found among the existing users of the organization by the email from `Contact role="endUser"` or the `UserEmail` extrinsic, so each employee shops and orders under their own account. Mappings are managed from the organization details blade in the admin.
* **One-time session tokens**: each setup request issues a cryptographically random 32-byte token. The database stores only its SHA-256 hash, and the token is redeemed atomically, exactly once, before its lifetime ends (15 minutes by default).
* **`punchout` OAuth grant type**: `connect/token` with `grant_type=punchout` redeems the session token and issues an access token for the user of the session. The token is valid until the session expires (4 hours by default), carries `channelId` and `channelSessionId` claims, and comes without a refresh token. For an organization mapping, the `organization_id` claim is the mapped organization.
* **Organization scoping**: when a request carries a punchout principal, the buyer's available organizations are narrowed to the current organization through the Profile Experience API pipeline.
* **Per-store switch**: setup and order requests are rejected unless the `Punchout.Enabled` setting is turned on for the configured store.
* **Extensibility**: each integration can use its own `IPunchoutHandler` to customize or reject the setup, the order message, and the order. New cXML request types can be added as `ICxmlRequestHandler` implementations, and models are created through `AbstractTypeFactory`.
* **Multi-database support**: SQL Server, MySQL, and PostgreSQL through dedicated EF Core provider assemblies.

## Configuration

### Punchout Integrations

Integrations are defined in the `Punchout` section of the platform configuration (`appsettings.json`, environment variables, or any other configuration provider). Each entry is matched to an incoming request by its shared secret.

```json
{
  "Punchout": {
    "Configurations": [
      {
        "Id": "my-config",
        "StoreId": "B2B-store",
        "SenderDomain": "NetworkId",
        "SharedSecret": "<strong-random-secret>",
        "AllowedReturnUrls": [
          "https://acme.coupahost.com/punchout/checkout*"
        ],
        "TokenLifeTime": "00:15:00",
        "SessionLifeTime": "04:00:00",
        "DefaultShipmentMethodCode": "FixedRate",
        "DefaultPaymentMethodCode": "DefaultManualPaymentMethod",
        "UpdatableOrderStatuses": [ "New", "Pending" ]
      }
    ]
  }
}
```

| Property | Type | Default | Description |
|----------|------|---------|-------------|
| `Id` | String | — | Unique integration identifier. It is stored in the punchout session and in the order requests to find the integration in later transactions, so do not change it while sessions are active |
| `StoreId` | String | — | Store that serves the punchout session. The store must have the `Punchout.Enabled` setting turned on and a `Url` or `SecureUrl`, which is used to build the start page |
| `SharedSecret` | String | — | Value expected in `Header/Sender/Credential/SharedSecret` of the `PunchOutSetupRequest` and `OrderRequest`. Must be unique for each integration |
| `SenderDomain` | String | *(not checked)* | Expected `domain` attribute of `Header/Sender/Credential`. Leave empty to skip the check |
| `AllowedReturnUrls` | String[] | *(any URL)* | Allowed `BrowserFormPost` URLs, either exact or a prefix ending with `*`. If the list is empty, any URL is accepted |
| `TokenLifeTime` | TimeSpan | `00:15:00` | How long the start page URL can be redeemed |
| `SessionLifeTime` | TimeSpan | `04:00:00` | How long the buyer can shop and return the requisition after the setup request. This is also the access token lifetime |
| `DefaultShipmentMethodCode` | String | — | Code of the shipping method added to the order when an `OrderRequest` is received. If empty or not available for the order, the shipment is added without a shipping method |
| `DefaultPaymentMethodCode` | String | — | Code of the payment method added to the order when an `OrderRequest` is received. If empty or not available for the store, the payment is added without a payment method |
| `UpdatableOrderStatuses` | String[] | `New`, `Pending` | Customer order statuses in which an `update` `OrderRequest` can still change the order |
| `HandlerTypeName` | String | *(default handler)* | Name of the `IPunchoutHandler` registered with `AddPunchoutHandler<THandler>(name)` (the class name if `name` is omitted) that customizes this integration. If empty, the last `IPunchoutHandler` registered with `AddTransient<IPunchoutHandler, THandler>()` is used, so such a registration replaces the default handler for all integrations. If the named handler is not registered, the integration's transactions fail with a configuration error |

`Id`, `StoreId`, and `SharedSecret` are required, and `Id` and `SharedSecret` must be unique. The configurations are validated on the platform start, and the platform does not start if any of them is invalid.

### Request Size Limit

```json
{
  "Punchout": {
    "MaxRequestBodySize": 5242880
  }
}
```

| Property | Type | Default | Description |
|----------|------|---------|-------------|
| `MaxRequestBodySize` | Number | `5242880` (5 MB) | Largest cXML request body, in bytes, accepted by `POST api/punchout/cxml`. A larger request is answered with the cXML status `400 Bad Request` and is not processed. Must be greater than zero. Raise it if your procurement system sends larger documents |

The same limit, counted in characters, applies to every document read by `ICxmlSerializer.Deserialize`.

A cXML request whose `Header/Sender/Credential/SharedSecret` matches none of the `Configurations` is answered with the cXML status `401 Unauthorized` by `CxmlRequestDispatcher` before any request handler runs. If your project authenticates requests another way (for example, it overrides `BasePunchoutProcessor.FindConfiguration` to read configurations from another source, or adds an `ICxmlRequestHandler` for requests without a shared secret), override `CxmlRequestDispatcher.IsAuthenticated` as well.

### Store Settings

| Setting | Type | Default | Description |
|---------|------|---------|-------------|
| `Punchout.Enabled` | Boolean | `false` | Turns on punchout for the store. While it is off, setup requests, requisition returns, and order requests for the store are rejected. This is a public setting, so the storefront can read it |

### User and Organization Mappings

The external identity of a request (`Header/Sender/Credential/Identity`) must be mapped either to a platform security account or to an organization. Only **active** mappings are used, and the mapping is checked again when the session token is redeemed.

#### User mapping

All the punchout sessions and orders of the identity belong to one account. Open a contact in the admin and use the **Punchout user** widget on the contact details blade. A user mapping is valid when:

* the external identity is not empty and is not used by another user mapping
* the account belongs to the contact
* the account is a customer account and not an administrator

#### Organization mapping

Each user of the procurement system shops under their own account in the organization. Open an organization in the admin and use the **Punchout organization** widget on the organization details blade. An organization mapping is valid when the external identity is not empty and is not used by another organization mapping, the organization exists, and the organization has no other organization mapping. All the sessions of an organization share their requisitions, so one organization is linked to one procurement identity.

The same identity may have both a user mapping and an organization mapping. The user mapping takes precedence.

For an organization mapping, each `PunchOutSetupRequest` and `OrderRequest` must identify the end user by email: the `Email` of `Contact role="endUser"` (or of the first contact if there is no `endUser`) or, if the contact has no email, the `UserEmail` extrinsic. The user is found among the existing accounts with that email that:

* are customer accounts and not administrators
* belong to a contact that is a member of the mapped organization
* are not bound to another store
* are not locked out

The request is rejected if there is no email, no such user, or more than one. Users are not created automatically and are not found by user name.

### Permissions

| Permission | Description |
|------------|-------------|
| `punchout:access` | Open the Punchout module |
| `punchout:read` | View punchout user and organization mappings |
| `punchout:create` | Create punchout user and organization mappings |
| `punchout:update` | Update punchout user and organization mappings |
| `punchout:delete` | Delete punchout user and organization mappings |

## Architecture

The module follows the layered architecture used across Virto Commerce platform modules:

```
┌──────────────────────────────────────────────────────────────┐
│  Web Layer (cXML & REST controllers, Admin UI, Module init)  │
├──────────────────────────────────────────────────────────────┤
│  Experience API Layer (createPunchoutRequisition mutation,   │
│  default handler, order message builder, Profile middleware) │
├──────────────────────────────────────────────────────────────┤
│  Data Layer (cXML services, processors, sessions, grant)     │
├──────────┬──────────────┬──────────────┬─────────────────────┤
│ SqlServer│    MySql     │  PostgreSql  │  DB Providers       │
├──────────┴──────────────┴──────────────┴─────────────────────┤
│  Core Layer (cXML & domain models, interfaces, constants)    │
└──────────────────────────────────────────────────────────────┘
```

| Project | Content |
|---------|---------|
| `VirtoCommerce.Punchout.Core` | cXML and domain models, service interfaces, events, constants, `AddPunchoutHandler` extension |
| `VirtoCommerce.Punchout.Data` | cXML serializer, dispatcher, request handlers and mappers, setup / order message / order request processors, CRUD and search services, `punchout` grant handler, validators, EF Core repository |
| `VirtoCommerce.Punchout.Data.SqlServer` / `.MySql` / `.PostgreSql` | Database migrations |
| `VirtoCommerce.Punchout.ExperienceApi` | `createPunchoutRequisition` GraphQL mutation, `DefaultPunchoutHandler`, `PunchoutOrderMessageBuilder`, organization scoping middleware |
| `VirtoCommerce.Punchout.Web` | Module initialization, REST controllers, admin UI, localizations |

### PunchOut Setup Flow

1. The buyer clicks the supplier's catalog in the procurement system, for example Coupa, which then sends a cXML `PunchOutSetupRequest` to `POST api/punchout/cxml`.
2. `PunchoutController` deserializes the document with DTD processing and external entity resolution disabled. `CxmlRequestDispatcher` routes it to the handler that can process it, `CxmlPunchoutSetupRequestHandler`.
3. `PunchoutSetupMapper` converts the cXML document into a protocol-independent `PunchoutSetupRequest`.
4. `PunchoutSetupProcessor` validates the request:
   * a configuration matches the shared secret, compared in constant time
   * the sender domain matches, if configured
   * the return URL is in the allow list, if configured
   * an **active** mapping exists for `Header/Sender/Credential/Identity`, a user mapping takes precedence over an organization mapping
   * for an organization mapping, exactly one user of the organization has the end user email (see [User and Organization Mappings](#user-and-organization-mappings))
   * the configured store exists, has punchout enabled, and has a storefront URL
5. A `PunchoutSession` is prepared, storing the configuration, mapping, user, organization (for an organization mapping), buyer cookie, buyer, supplier, and sender identities and domains, return URL, session and token expiration dates, and the token hash. The integration's `IPunchoutHandler.HandleSetupAsync` can change or reject it.
6. The session is saved, and the cXML `PunchOutSetupResponse` returns the start page `{storefrontUrl}/punchout/{sessionToken}`.
7. The buyer's browser opens the start page. The storefront calls `connect/token` with `grant_type=punchout&session_token={sessionToken}`.
8. `PunchoutGrantTypeHandler` redeems the token atomically, checks that the session has not expired, the user exists, is a customer and not an administrator, is not locked out, and is allowed to sign in, and the mapping of the session is still active and still points to the same user, or to the same organization the user is still a member of. It then issues an access token that expires with the session.
9. For an organization mapping, the grant passes the session organization as the `organization_id` token request parameter. The Customer module validates the user's access to it, sets the `organization_id` claim, and makes it the contact's current organization. `PunchoutOrganizationRequestValidator` rejects the token request if the organization was replaced with another organization of the user, for example because the user is locked in the mapped one.
10. While the buyer shops, `PunchoutContactOrganizationsMiddleware` limits the contact's organizations to the current one.

### Requisition Return Flow (PunchOutOrderMessage)

1. The buyer selects the cart items for checkout and clicks the button that returns the requisition. The storefront calls the `createPunchoutRequisition` mutation on the `graphql/punchout` endpoint with the punchout access token.
2. `CreatePunchoutRequisitionCommandHandler` takes the session ID from the `channelSessionId` claim and calls `PunchoutOrderMessageProcessor`.
3. The processor checks that the session exists and belongs to the current user and store, the store has punchout enabled, the session is still active and has not been returned, and its configuration still exists.
4. The integration's `IPunchoutHandler.HandleOrderMessageAsync` builds the cXML. `DefaultPunchoutHandler` loads the buyer's cart and fails with `CartNotFound` or `CartIsEmpty` if there is nothing to return. Otherwise `PunchoutOrderMessageBuilder` builds the `PunchOutOrderMessage`:
   * `From` and `Sender` carry the supplier credentials from the setup request, and `To` carries the buyer credentials
   * `BuyerCookie` is the one received in the setup request, and `operationAllowed` is `create`
   * `Total` is the sum of the line extended prices. Cart-level discounts, shipping, and taxes are not included
   * each `ItemIn` has the SKU as `SupplierPartID`, `{lineItemId};{sessionId}` as `SupplierPartAuxiliaryID`, the placed price as `UnitPrice`, the product measure unit (`EA` by default), and a placeholder classification (`Custom` / `00000000`)
5. The session is atomically switched from `Active` to `Returned`, so it cannot return a second requisition. The cXML is stored in `PunchoutOrderMessage`, and every sent cart line item is stored in `PunchoutRequisitionItem` as a snapshot (product, catalog, SKU, name, quantity, list price, discount, placed price, tax rate, dimensions). The customer order is created from this snapshot later, not from the cart.
6. If the handler implements `IPunchoutOrderMessageReturnedHandler`, its `HandleOrderMessageReturnedAsync` is called. `DefaultPunchoutHandler` removes the sent items from the cart: the buyer keeps them in the requisition, and the next punchout session must not send them again. Items that were not selected for checkout stay in the cart.
7. The mutation returns the procurement system's return URL, the form field name (`cxml-urlencoded`), and the cXML. The storefront posts the form to the procurement system. If the requisition cannot be returned, only an error code is returned and the details are logged.

### Order Flow (OrderRequest)

1. After the requisition is approved, the procurement system sends a cXML `OrderRequest` to `POST api/punchout/cxml`. `CxmlPunchoutOrderRequestHandler` and `PunchoutOrderMapper` convert it into a `PunchoutOrderRequestData`, including addresses, contacts, items, classifications, and accounting distributions.
2. `PunchoutOrderRequestProcessor` authenticates the request in the same way as the setup request: shared secret, sender domain, and an active user or organization mapping for `Header/Sender/Credential/Identity`. Requests that do not match any configuration are not stored.
3. The processor looks for an earlier request with the same `payloadID`. For a `new` order it also looks for the latest completed or in-progress request of any type with the same `orderID`: a `new` order that comes after an `update` of the same purchase order (resent or delayed) must not create a second customer order. A completed request returns its stored result, and a request still in progress returns `OrderInProgress`. Failed and rejected requests are processed again.
4. The order is validated:
   * the store exists and has punchout enabled
   * the order type is `new` (the default when the `type` attribute is missing), `update`, or `delete`
   * `payloadID` (up to 512 characters), `orderID` (up to 256 characters), the `Total` currency, and items are present
   * every item has a `lineNumber` (up to 128 characters, unique within the order), a `SupplierPartID`, a positive quantity, and a non-negative unit price in the order currency
   * the order currency is available in the store
   * for an organization mapping, the end user of the request is found in the organization by email, as in the setup request. This applies to `new`, `update`, and `delete` orders. The end user does not have to be the user who started the punchout session, but both must be users of the organization

   The requisition checks below are run by the handler (`DefaultPunchoutHandler` calls `IPunchoutRequisitionService`) after the request is stored, a mismatch rejects the request in the same way:

   * every line orders a requisition item. The procurement system groups the requisition lines into purchase orders by supplier, so one purchase order may contain items returned by several punchout sessions, and the items of one session may be split between purchase orders. Each line references its own session in `SupplierPartAuxiliaryID` (`{lineItemId};{sessionId}`). Without a session reference, the item is found by its line item id among all the requisitions returned to the user, and it is rejected if more than one requisition contains it
   * for an organization mapping, the items are looked up in the sessions of the organization mapping started by any user of the organization, so one purchase order may combine the requisitions of several employees. An item from a session of another organization or of a user mapping is rejected
   * every line has a unique `SupplierPartAuxiliaryID`, its session has returned a requisition for the same user (or organization) and integration, and the item is in the snapshot of that requisition with the same SKU, currency, quantity, and unit price rounded to two decimals
   * no item is already ordered by another purchase order
5. The request is stored with the `Processing` status. The unique index on the configuration and `payloadID` stops a concurrent duplicate.
6. The handler reserves the requisition items for the purchase order in `PunchoutOrderLine`. Its unique index on the configuration, session, and line item stops a concurrent purchase order that orders the same item, that request is rejected.
7. The integration's `IPunchoutHandler.HandleOrderRequestAsync` creates the order. `DefaultPunchoutHandler` calls `IPunchoutCustomerOrderService`, which builds a cart that is not stored and converts it with the Orders module `ICustomerOrderBuilder`, the same conversion as at a checkout:
   * the line items are taken from the requisition snapshots with the prices sent to the buyer, the prices are not calculated again. The quantity and the line number come from the purchase order
   * the purchase order number is `orderID`. For a user mapping, the customer is the mapped user with the first organization of its contact. For an organization mapping, the customer is the end user of the request, and the order belongs to the mapped organization
   * the `ShipTo` and `BillTo` addresses are added (ISO alpha-2 country codes are converted to alpha-3, and `DeliverTo` becomes the first and last name)
   * one shipment with all the items gets the `DefaultShipmentMethodCode` method and its rate, and a payment with `DefaultPaymentMethodCode` covers the total
8. The request is stored as `Completed` with the customer order ID, `Rejected` if the order content is invalid, or `Failed` for other errors. The handler releases the items it reserved when the order is not created. The cXML response carries the outcome.

#### Order Updates (`type="update"`)

An update carries the full new content of the purchase order. Instead of the requisition checks of step 4, the processor checks the version of the purchase order:

* returns `OrderInProgress` while another document of the same `orderID` is being processed
* rejects a `DocumentReference` that belongs to another `orderID`. The reference may point to any earlier version, including a rejected one; an unknown reference is ignored
* takes the last `Completed` request with the same `orderID` as the current version, which references the customer order
* when `orderVersion` is present, requires a number greater than the current version (a `new` order without `orderVersion` is version 1)
* rejects a resent failed or rejected document when the current version was received after it. Without `orderVersion` the order of the versions is known only from the time they were received, so an old version cannot overwrite a newer one
* when no version of the order is `Completed` (the `new` order was rejected or failed, so no customer order exists), processes the update as a `new` order with the requisition checks of step 4. The buyer does not send `new` again for the same `orderID`, so otherwise every next update would be rejected

Then the handler, with `IPunchoutRequisitionService`:

* matches the lines with the items ordered by the purchase order by `lineNumber`, as the handler matches the customer order lines. A known line number must order the same requisition item as before, the handler compares it with the customer order. A new line number is checked against its requisition snapshot, as for a `new` order but without the quantity, and its item must not be ordered by another line. The items of the line numbers missing from the update are released

`IPunchoutCustomerOrderService` then loads the customer order and:

* rejects the update if the order is in another store, belongs to another organization than the organization mapping, cancelled, in a status not listed in `UpdatableOrderStatuses`, or has an authorized, captured, or refunded payment
* matches the lines by `ItemOut/@lineNumber` with the order line purchase order line number. SKU and unit price (rounded to two decimals) must match the order line, and the quantity must be a whole number
* a line that is not in the order is added from its requisition snapshot, its quantity must match the requisition
* keeps the customer of the order, even when the update comes from another end user of the organization
* sets the new quantities (also in the shipment items), removes the lines missing from the update, and adds the new lines to the first shipment. Lines without a purchase order line number, such as gifts, are kept. The removed requisition items are released and may be ordered by another purchase order
* replaces the `ShipTo` and `BillTo` addresses of the order, its shipments, and payments, keeps the shipment price, and sets the payment amount to the new order total
* saves the order: the totals are recalculated and the order row version rejects a concurrent change

#### Order Cancellation (`type="delete"`)

The processor finds the current version of the purchase order and checks `DocumentReference` and `orderVersion` in the same way as for an update. `IPunchoutCustomerOrderService` does not delete anything, it cancels the customer order:

* rejects the delete if the order is in another store, belongs to another organization than the organization mapping, or is in a status not listed in `UpdatableOrderStatuses`. Processed payments do not block the cancellation
* sets `CancelledState` to `Requested` on every payment that is not cancelled yet
* sets `IsCancelled`, the `Cancelled` status, `CancelledDate`, and the delete request's `payloadID` as `CancelReason`, and saves the order. The requisition items of the purchase order are released
* returns `200 OK` without changes if the order is already cancelled, e.g. the buyer resent the delete with a new `payloadID`
* returns `200 OK` without changes if no customer order exists for the `orderID`, e.g. the `new` order was rejected and the buyer cancels the purchase order. The request is stored as `Completed` without a customer order

### cXML Status Codes

The HTTP status code is always `200 OK`. Procurement systems read the outcome from the cXML `Status` element.

| Outcome | cXML status |
|---------|-------------|
| Not a well-formed cXML document, no `Request` element | `400 Bad Request` |
| Unsupported request type | `450 Not Implemented` |
| Unexpected error | `500 Internal Server Error` |

#### PunchOutSetupRequest

| Setup outcome | cXML status |
|---------------|-------------|
| `Success` | `200 OK` (with `StartPage` URL) |
| `InvalidRequest`, `ReturnUrlNotAllowed` | `400 Bad Request` |
| `InvalidCredentials`, `UserNotFound`, `AmbiguousUser` | `401 Unauthorized` |
| `StoreNotConfigured`, `ConfigurationError`, `SetupError` | `500 Internal Server Error` |

#### OrderRequest

| Order outcome | cXML status |
|---------------|-------------|
| `Success` | `200 OK` |
| `InvalidRequest`, `CurrencyNotSupported` | `400 Bad Request` |
| `InvalidCredentials`, `UserNotFound` | `401 Unauthorized` |
| `UnsupportedOrderType` | `450 Not Implemented` |
| `OrderInProgress` | `500 Internal Server Error` (the buyer can retry later) |
| `StoreNotConfigured`, `ConfigurationError`, `OrderError` | `500 Internal Server Error` |

`UserNotFound` means that the identity has no active mapping. For an organization mapping, an end user without email, not found in the organization, or found more than once is `InvalidRequest`, and the request is stored as `Rejected`.

The status text of a rejected order explains the reason, for example the order line that does not match the requisition.

#### Requisition return error codes

The `createPunchoutRequisition` mutation returns one of these codes in `errorCode`: `SessionNotFound`, `SessionExpired`, `SessionReturned`, `StoreNotConfigured`, `ConfigurationError`, `MessageError`, and, from `DefaultPunchoutHandler`, `CartNotFound` and `CartIsEmpty`.

## Extensibility

### Punchout handler

The processors authenticate the requests, validate their content and store the transactions. `IPunchoutHandler` is the business extension point of each transaction: the cart, the requisition items and the customer order.

| Method | Called | Default behavior |
|--------|--------|------------------|
| `HandleSetupAsync` | Before the session is saved | Nothing |
| `HandleOrderMessageAsync` | Before the session is marked as returned | Builds the `PunchOutOrderMessage` and the item snapshot from the cart |
| `HandleOrderRequestAsync` | After the order request is validated and stored as `Processing` | Matches the lines with the requisition snapshots, reserves the items, and creates, changes, or cancels the customer order |

A handler may also implement `IPunchoutOrderMessageReturnedHandler`. Its `HandleOrderMessageReturnedAsync` is called after the session is returned and the message is stored, a failure is logged only. `DefaultPunchoutHandler` removes the sent items from the cart there.

`DefaultPunchoutHandler` delegates to two services that can be overridden separately:

* `IPunchoutRequisitionService` matches the purchase order lines with the requisition items and reserves or releases them
* `IPunchoutCustomerOrderService` creates, updates, and cancels the customer order

A handler calls `context.Fail(code, message)` to stop the transaction. Nothing is persisted, and the code is returned to the buyer.

To customize one integration, derive from `DefaultPunchoutHandler`, register it with a name, and set that name in the integration's `HandlerTypeName`:

```csharp
serviceCollection.AddPunchoutHandler<AcmePunchoutHandler>("Acme");
```

To replace the default handler for all integrations without `HandlerTypeName`, register it as `IPunchoutHandler`:

```csharp
serviceCollection.AddTransient<IPunchoutHandler, MyPunchoutHandler>();
```

`PunchoutOrderMessageBuilder` (`IPunchoutOrderMessageBuilder`) can be overridden to change the `PunchOutOrderMessage` content, for example to send real UNSPSC classifications instead of the placeholder.

### Mapping and user resolution

* `GetMappingIdentity` of the setup and order request processors returns the identity the mapping is looked up by, `Header/Sender/Credential/Identity` by default. Override it to map, for example, `Header/From/Credential/Identity` instead.
* `IPunchoutUserPolicy` decides which accounts may be mapped or found in an organization (customer accounts that are not administrators by default). It is shared by the user mapping validation, the end user lookup, and the `punchout` grant.
* `IPunchoutOrganizationUserResolver` finds the end user of an organization mapping by email and checks the organization membership when the session token is redeemed.

### cXML request types

Register an `ICxmlRequestHandler` to support another cXML request type or to replace a built-in handler. The dispatcher uses the last registered handler whose `CanHandle` returns `true`.

## Components

### Key Services

| Service | Interface | Responsibility |
|---------|-----------|----------------|
| `CxmlSerializer` | `ICxmlSerializer` | Secure XML (de)serialization of cXML documents, including the cXML DOCTYPE |
| `CxmlRequestDispatcher` | `ICxmlRequestDispatcher` | Single entry point that routes a cXML request to the matching handler, where the last registered handler wins |
| `CxmlPunchoutSetupRequestHandler` | `ICxmlRequestHandler` | Handles `PunchOutSetupRequest`: maps the document, calls the setup processor, and maps the response |
| `CxmlPunchoutOrderRequestHandler` | `ICxmlRequestHandler` | Handles `OrderRequest`: maps the document, calls the order request processor, and maps the response |
| `CxmlResponseFactory` | `ICxmlResponseFactory` | Creates cXML documents and responses with a new `payloadID`, timestamp, and status |
| `PunchoutSetupMapper` | `IPunchoutSetupMapper` | Translates between cXML documents and `PunchoutSetupRequest` / `PunchoutSetupResult` |
| `PunchoutOrderMapper` | `IPunchoutOrderMapper` | Translates between cXML documents and `PunchoutOrderRequestData` / `PunchoutOrderResult` |
| `PunchoutSetupProcessor` | `IPunchoutSetupProcessor` | Validates the setup request, creates the session, and builds the start page URL |
| `PunchoutOrderMessageProcessor` | `IPunchoutOrderMessageProcessor` | Validates the session, calls the handler to build the `PunchOutOrderMessage`, marks the session as returned, and stores the message |
| `PunchoutOrderRequestProcessor` | `IPunchoutOrderRequestProcessor` | Authenticates and validates the `OrderRequest`, handles duplicates and versions, calls the handler, and stores the outcome |
| `PunchoutHandlerFactory` | `IPunchoutHandlerFactory` | Resolves the `IPunchoutHandler` of an integration by `HandlerTypeName` |
| `DefaultPunchoutHandler` | `IPunchoutHandler`, `IPunchoutOrderMessageReturnedHandler` | Default transaction logic: builds the order message from the cart, clears the cart, and routes the order requests |
| `PunchoutRequisitionService` | `IPunchoutRequisitionService` | Matches the purchase order lines with the requisition snapshots, reserves the requisition items for a purchase order, and releases them |
| `PunchoutCustomerOrderService` | `IPunchoutCustomerOrderService` | Creates the customer order from the requisition snapshots, applies updates, and cancels it |
| `PunchoutOrderMessageBuilder` | `IPunchoutOrderMessageBuilder` | Builds the cXML `PunchOutOrderMessage` from the session and the cart |
| `PunchoutSessionService` / `PunchoutSessionSearchService` | `IPunchoutSessionService` / `IPunchoutSessionSearchService` | CRUD and search for punchout sessions |
| `PunchoutSessionManagementService` | `IPunchoutSessionManagementService` | Atomic, one-time redemption of session tokens and switching sessions to `Returned` |
| `PunchoutOrderMessageService` / `PunchoutOrderMessageSearchService` | `IPunchoutOrderMessageService` / `IPunchoutOrderMessageSearchService` | CRUD and search for the stored order messages |
| `PunchoutOrderRequestService` / `PunchoutOrderRequestSearchService` | `IPunchoutOrderRequestService` / `IPunchoutOrderRequestSearchService` | CRUD and search for the stored order requests |
| `PunchoutRequisitionItemService` | `IPunchoutRequisitionItemService` | Finds the requisition items returned to a user, or to the sessions of an organization mapping, by their line item ids, in one query |
| `PunchoutOrderLineService` / `PunchoutOrderLineSearchService` | `IPunchoutOrderLineService` / `IPunchoutOrderLineSearchService` | CRUD and search for the requisition items ordered by purchase orders. They are always read from the database (`CacheDisabler`), the unique index rejects an item reserved by a concurrent purchase order |
| `PunchoutUserMappingService` / `PunchoutUserMappingSearchService` | `IPunchoutUserMappingService` / `IPunchoutUserMappingSearchService` | CRUD and search for the mappings of external identities to users and organizations |
| `PunchoutOrganizationUserResolver` | `IPunchoutOrganizationUserResolver` | Finds the end user of an organization mapping by email and checks the organization membership |
| `PunchoutUserPolicy` | `IPunchoutUserPolicy` | Decides which accounts may take part in punchout |
| `PunchoutGrantTypeHandler` | `GrantTypeHandlerBase` | `punchout` OAuth grant: redeems the session token and issues a session-bound access token |
| `PunchoutOrganizationRequestValidator` | `ITokenRequestValidator` | Rejects a `punchout` token request whose organization differs from the organization of the session |

### Domain Events

| Event | Raised when |
|-------|-------------|
| `PunchoutSessionChangingEvent` / `PunchoutSessionChangedEvent` | A punchout session is created, updated, or deleted |
| `PunchoutUserMappingChangingEvent` / `PunchoutUserMappingChangedEvent` | A user mapping is created, updated, or deleted |
| `PunchoutOrderMessageChangingEvent` / `PunchoutOrderMessageChangedEvent` | An order message is created, updated, or deleted |
| `PunchoutOrderRequestChangingEvent` / `PunchoutOrderRequestChangedEvent` | An order request is created, updated, or deleted |
| `PunchoutOrderLineChangingEvent` / `PunchoutOrderLineChangedEvent` | A requisition item is reserved for a purchase order or released |

Token redemption and the switch to `Returned` update the session directly in the database and do not raise events.

### Data Model

| Table | Purpose |
|-------|---------|
| `PunchoutSession` | Punchout sessions: store, configuration, mapping, user, organization (for an organization mapping), buyer cookie, buyer, supplier, and sender identities and domains, return URL, status (`Active` or `Returned`), start page, session and token expiration dates, token hash (unique), and redemption flag |
| `PunchoutUserMapping` | Links an external identity either to a platform user (`UserId`, `UserName`) and the contact (`MemberId`) that owns the account, or to an organization (`OrganizationId`, `OrganizationName`), with an active flag. An identity has at most one mapping of each kind, and an organization has at most one organization mapping |
| `PunchoutOrderMessage` | cXML of the `PunchOutOrderMessage` returned for a session. Deleted together with the session |
| `PunchoutRequisitionItem` | Snapshot of the cart line items sent in an order message: message, session, line item (unique within the message), product, catalog, SKU, name, quantity, prices, discount, tax, and dimensions. Deleted together with the message |
| `PunchoutOrderLine` | Requisition items ordered by purchase orders: configuration, session, cart line item (unique together), purchase order number, line number, and the order request that added the item |
| `PunchoutOrderRequest` | Received `OrderRequest` documents: configuration, store, `payloadID` (unique within the configuration), sender and buyer identities, user (the end user for an organization mapping), order type, purchase order number and date, currency, total, created customer order, status (`Processing`, `Completed`, `Failed`, or `Rejected`), and error code and message |

### REST API

#### cXML endpoint

| Method | Endpoint | Auth | Description |
|--------|----------|------|-------------|
| `POST` | `api/punchout/cxml` | Anonymous (shared secret in the cXML header) | Process a cXML request (`PunchOutSetupRequest` or `OrderRequest`) |
| `POST` | `connect/token` | `grant_type=punchout`, `session_token` | Redeem a punchout session token for an access token |

#### User mappings

Base route: `api/punchout-user-mappings`

| Method | Endpoint | Permission | Description |
|--------|----------|------------|-------------|
| `POST` | `/search` | `punchout:read` | Search user and organization mappings, e.g. by `memberIds` or `organizationIds` |
| `GET` | `/{id}` | `punchout:read` | Get a user mapping by ID |
| `GET` | `/new` | `punchout:read` | Get a new, active user mapping template |
| `POST` | `/` | `punchout:create` | Create a user mapping |
| `PUT` | `/` | `punchout:update` | Update a user mapping |
| `DELETE` | `/?ids=` | `punchout:delete` | Delete user mappings |

### GraphQL API

The module registers its own schema at `graphql/punchout`.

| Operation | Type | Description |
|-----------|------|-------------|
| `createPunchoutRequisition` | Mutation | Builds the `PunchOutOrderMessage` for the punchout session of the current access token and returns the data the storefront posts to the procurement system |

```graphql
mutation {
  createPunchoutRequisition(
    command: { storeId: "B2B-store", currencyCode: "USD", cultureName: "en-US" }
  ) {
    url
    formField
    cxml
    errorCode
  }
}
```

`storeId` is required. `currencyCode` and `cultureName` default to the store's default currency and language. The session ID is taken from the access token, so the mutation works only with a token issued by the `punchout` grant.

## Dependencies

| Module | Purpose |
|--------|---------|
| `VirtoCommerce.Customer` | Contacts and organizations that own the mapped security accounts, organization membership, and the `organization_id` token claim |
| `VirtoCommerce.Store` | Store storefront URL, currencies, and the `Punchout.Enabled` store setting |
| `VirtoCommerce.ProfileExperienceApiModule` | `ContactOrganizationsContext` pipeline used to scope organizations for punchout users |
| `VirtoCommerce.XCart` | Loading the cart for the `PunchOutOrderMessage` and removing the sent items |
| `VirtoCommerce.XOrder` | Brings the Orders, Shipping, and Payment modules: the customer order builder, the order services, and the shipping and payment methods |

The storefront side of the flow (the `/punchout/{sessionToken}` start page, the token exchange, and posting the requisition back to the procurement system) is implemented in [vc-frontend](https://github.com/VirtoCommerce/vc-frontend).

## Documentation

* [cXML protocol specification](https://cxml.org/)
* [View on GitHub](https://github.com/VirtoCommerce/vc-module-punchout/)

## References

* [Deployment](https://docs.virtocommerce.org/platform/developer-guide/Tutorials-and-How-tos/Tutorials/deploy-module-from-source-code/)
* [Installation](https://docs.virtocommerce.org/platform/user-guide/modules-installation/)
* [Home](https://virtocommerce.com)
* [Community](https://www.virtocommerce.org)
* [Download latest release](https://github.com/VirtoCommerce/vc-module-punchout/releases/latest)

## License

Copyright (c) Virto Solutions LTD.  All rights reserved.

This software is licensed under the Virto Commerce Open Software License (the "License"); you
may not use this file except in compliance with the License. You may
obtain a copy of the License at http://virtocommerce.com/opensourcelicense.

Unless required by the applicable law or agreed to in written form, the software
distributed under the License is provided on an "AS IS" BASIS,
WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or
implied.
